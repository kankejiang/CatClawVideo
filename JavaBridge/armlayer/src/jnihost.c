/*
 * jnihost —— B+C 方案的 ARM 侧宿主（aarch64，跑在 qemu-user 下）
 *
 * 职责：给 FishGuard 的 AArch64 .so 造一个最小 JNI 环境，
 * 调 Java_com_github_catvod_utils_FishNative_register(env, clazz) 让它 RegisterNatives，
 * 于是 48 个 native 方法的真实地址就落到我们手里；
 * 然后从 stdin 读命令、调用对应函数、把结果写 stdout。
 *
 * 对象模型：jstring/jbyteArray 都是我们自己 malloc 的小结构体，native 侧只要
 * 通过 JNI 函数访问就永远看不到真 JVM 的布局。
 */
#include <jni.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <dlfcn.h>
#include <stdint.h>
#include "jni_stubs.h"

#define MAX_METHODS 256

typedef struct { char* utf8; jsize len; } StrObj;
typedef struct { unsigned char* data; jsize len; } BytesObj;

static JNINativeMethod g_methods[MAX_METHODS];
static int g_methodCount = 0;
static JavaVM* g_vm = NULL;
static char g_lastError[512];
FILE* g_log = NULL;

/* 壳有可能 freopen /dev/null 掉 stdout/stderr（反调试常见手段）——
   所以诊断日志一律写独立文件，且在 dlopen 之前就打开并立即 flush。 */
#define LOGF(...) do { if (g_log) { fprintf(g_log, __VA_ARGS__); fflush(g_log); } } while (0)

/* ── 字符串/数组 ── */
static StrObj* newStr(const char* utf8) {
    StrObj* s = (StrObj*)calloc(1, sizeof(StrObj));
    s->utf8 = strdup(utf8 ? utf8 : "");
    s->len = (jsize)strlen(s->utf8);
    return s;
}

static jstring impl_NewStringUTF(JNIEnv* e, const char* utf8) {
    (void)e; return (jstring)newStr(utf8);
}

static const char* impl_GetStringUTFChars(JNIEnv* e, jstring js, jboolean* isCopy) {
    (void)e; if (isCopy) *isCopy = JNI_FALSE;
    return js ? ((StrObj*)js)->utf8 : "";
}

static void impl_ReleaseStringUTFChars(JNIEnv* e, jstring js, const char* chars) {
    (void)e; (void)js; (void)chars;   /* g_methods 里的 string 都是常驻的，不回收 */
}

static jsize impl_GetStringLength(JNIEnv* e, jstring js) { (void)e; return js ? ((StrObj*)js)->len : 0; }
static jsize impl_GetStringUTFLength(JNIEnv* e, jstring js) { (void)e; return js ? ((StrObj*)js)->len : 0; }

static void impl_GetStringUTFRegion(JNIEnv* e, jstring js, jsize start, jsize len, char* buf) {
    (void)e;
    if (!js || !buf) return;
    StrObj* s = (StrObj*)js;
    if (start < 0) start = 0;
    if (start + len > s->len) len = s->len - start;
    if (len < 0) len = 0;
    memcpy(buf, s->utf8 + start, (size_t)len);
    buf[len] = 0;
}

static jbyteArray impl_NewByteArray(JNIEnv* e, jsize len) {
    (void)e;
    BytesObj* b = (BytesObj*)calloc(1, sizeof(BytesObj));
    b->len = len;
    b->data = (unsigned char*)calloc((size_t)(len > 0 ? len : 1), 1);
    return (jbyteArray)b;
}

static jsize impl_GetArrayLength(JNIEnv* e, jarray arr) { (void)e; return arr ? ((BytesObj*)arr)->len : 0; }

static jbyte* impl_GetByteArrayElements(JNIEnv* e, jbyteArray arr, jboolean* isCopy) {
    (void)e; if (isCopy) *isCopy = JNI_FALSE;
    return arr ? (jbyte*)((BytesObj*)arr)->data : NULL;
}

static void impl_ReleaseByteArrayElements(JNIEnv* e, jbyteArray arr, jbyte* elems, jint mode) {
    (void)e; (void)arr; (void)elems; (void)mode;
}

static void impl_GetByteArrayRegion(JNIEnv* e, jbyteArray arr, jsize start, jsize len, jbyte* buf) {
    (void)e;
    if (!arr || !buf) return;
    BytesObj* b = (BytesObj*)arr;
    if (start + len > b->len) len = b->len - start;
    if (len > 0) memcpy(buf, b->data + start, (size_t)len);
}

static void impl_SetByteArrayRegion(JNIEnv* e, jbyteArray arr, jsize start, jsize len, const jbyte* buf) {
    (void)e;
    if (!arr || !buf) return;
    BytesObj* b = (BytesObj*)arr;
    if (start + len > b->len) len = b->len - start;
    if (len > 0) memcpy(b->data + start, buf, (size_t)len);
}

/* ── 注册 ── */
static jint impl_RegisterNatives(JNIEnv* e, jclass cls, const JNINativeMethod* methods, jint n) {
    (void)e; (void)cls;
    for (jint i = 0; i < n && g_methodCount < MAX_METHODS; i++) {
        g_methods[g_methodCount].name = strdup(methods[i].name);
        g_methods[g_methodCount].signature = strdup(methods[i].signature);
        g_methods[g_methodCount].fnPtr = methods[i].fnPtr;
        g_methodCount++;
    }
    LOGF("[jnihost] RegisterNatives 收到 %d 个方法（累计 %d）\n", (int)n, g_methodCount);
    return JNI_OK;
}

static jint impl_UnregisterNatives(JNIEnv* e, jclass cls) { (void)e; (void)cls; return JNI_OK; }

/* ── 杂项 ── */
static jint impl_GetVersion(JNIEnv* e) { (void)e; return JNI_VERSION_1_6; }
static jclass impl_FindClass(JNIEnv* e, const char* name) { (void)e; (void)name; return (jclass)0x1; }
static jclass impl_GetObjectClass(JNIEnv* e, jobject o) { (void)e; (void)o; return (jclass)0x1; }
static jobject impl_NewGlobalRef(JNIEnv* e, jobject o) { (void)e; return o; }
static void impl_DeleteGlobalRef(JNIEnv* e, jobject o) { (void)e; (void)o; }
static jobject impl_NewLocalRef(JNIEnv* e, jobject o) { (void)e; return o; }
static void impl_DeleteLocalRef(JNIEnv* e, jobject o) { (void)e; (void)o; }
static jboolean impl_IsSameObject(JNIEnv* e, jobject a, jobject b) { (void)e; return a == b; }
static jint impl_Throw(JNIEnv* e, jthrowable t) { (void)e; (void)t; return 0; }
static jint impl_ThrowNew(JNIEnv* e, jclass c, const char* msg) {
    (void)e; (void)c;
    snprintf(g_lastError, sizeof(g_lastError), "%s", msg ? msg : "");
    LOGF("[jnihost] Java 异常: %s\n", g_lastError);
    return 0;
}
static jthrowable impl_ExceptionOccurred(JNIEnv* e) { (void)e; return NULL; }
static void impl_ExceptionClear(JNIEnv* e) { (void)e; }
static void impl_ExceptionDescribe(JNIEnv* e) { (void)e; }
static void impl_FatalError(JNIEnv* e, const char* msg) {
    (void)e; LOGF("[jnihost] FatalError: %s\n", msg ? msg : ""); exit(9);
}
static jint impl_GetJavaVM(JNIEnv* e, JavaVM** vm) { (void)e; if (vm) *vm = g_vm; return JNI_OK; }
static jint impl_MonitorEnter(JNIEnv* e, jobject o) { (void)e; (void)o; return 0; }
static jint impl_MonitorExit(JNIEnv* e, jobject o) { (void)e; (void)o; return 0; }
static jmethodID impl_GetMethodID(JNIEnv* e, jclass c, const char* n, const char* s) {
    (void)e; (void)c; (void)n; (void)s; return (jmethodID)0x1;
}
static jmethodID impl_GetStaticMethodID(JNIEnv* e, jclass c, const char* n, const char* s) {
    (void)e; (void)c; (void)n; (void)s; return (jmethodID)0x1;
}
static void* impl_GetPrimitiveArrayCritical(JNIEnv* e, jarray a, jboolean* isCopy) {
    (void)e; if (isCopy) *isCopy = JNI_FALSE; return a;
}
static void impl_ReleasePrimitiveArrayCritical(JNIEnv* e, jarray a, void* p, jint mode) {
    (void)e; (void)a; (void)p; (void)mode;
}


/* ── 高频回调：静态方法调用（壳会反射调 Java 侧工具）── */
static char g_lastStaticId[256];
static jmethodID impl_GetStaticMethodID2(JNIEnv* e, jclass c, const char* n, const char* s) {
    (void)e; (void)c;
    snprintf(g_lastStaticId, sizeof(g_lastStaticId), "%s%s", n ? n : "?", s ? s : "?");
    return (jmethodID)0x1;
}
static jobject impl_CallStaticObjectMethod(JNIEnv* e, jclass c, jmethodID m, ...) {
    (void)e; (void)c; (void)m;
    LOGF("[jnihost] CallStaticObjectMethod -> %s（返回占位对象）\n", g_lastStaticId);
    return (jobject)0x1;
}
static jboolean impl_ExceptionCheck(JNIEnv* e) { (void)e; return JNI_FALSE; }

/* ── CALL 协议：按签名派发 ── */
static unsigned char* hex2bytes(const char* hex, int* outLen) {
    int n = (int)strlen(hex) / 2;
    unsigned char* b = (unsigned char*)calloc((size_t)(n > 0 ? n : 1), 1);
    for (int i = 0; i < n; i++) {
        unsigned v = 0;
        sscanf(hex + i * 2, "%2x", &v);
        b[i] = (unsigned char)v;
    }
    *outLen = n;
    return b;
}

static void print_hex(const unsigned char* b, int n) {
    printf("B ");
    for (int i = 0; i < n; i++) printf("%02x", b[i]);
    printf("\n");
}

static void do_call(JNIEnv* env, int idx, char** argv, int argc) {
    const char* sig = g_methods[idx].signature;
    void* fn = g_methods[idx].fnPtr;
    LOGF("[jnihost] CALL %s %s（参数 %d 个）\n", g_methods[idx].name, sig, argc);

    /* 只有 0 参 / 1 参（String 或 byte[]）两类先打通，覆盖 spVer/hostAllowed/defCfg/_secText/aesDec */
    if (strcmp(sig, "()I") == 0) {
        jint v = ((jint(*)(JNIEnv*, jclass))fn)(env, (jclass)0x1);
        printf("I %d\n", (int)v);
    } else if (strcmp(sig, "()Z") == 0) {
        jboolean v = ((jboolean(*)(JNIEnv*, jclass))fn)(env, (jclass)0x1);
        printf("Z %d\n", (int)v);
    } else if (strcmp(sig, "()V") == 0) {
        ((void(*)(JNIEnv*, jclass))fn)(env, (jclass)0x1);
        printf("V ok\n");
    } else if (strcmp(sig, "()Ljava/lang/String;") == 0) {
        jstring v = ((jstring(*)(JNIEnv*, jclass))fn)(env, (jclass)0x1);
        printf("S %s\n", v ? ((StrObj*)v)->utf8 : "");
    } else if (strcmp(sig, "(Ljava/lang/String;)Ljava/lang/String;") == 0) {
        const char* text = (argc > 0) ? argv[0] : "";
        jstring a = (jstring)newStr(text);
        jstring v = ((jstring(*)(JNIEnv*, jclass, jstring))fn)(env, (jclass)0x1, a);
        printf("S %s\n", v ? ((StrObj*)v)->utf8 : "");
    } else if (strcmp(sig, "(Ljava/lang/String;)[B") == 0) {
        const char* text = (argc > 0) ? argv[0] : "";
        jstring a = (jstring)newStr(text);
        jbyteArray v = ((jbyteArray(*)(JNIEnv*, jclass, jstring))fn)(env, (jclass)0x1, a);
        if (!v) printf("ERR 返回 NULL\n");
        else print_hex(((BytesObj*)v)->data, ((BytesObj*)v)->len);
    } else if (strcmp(sig, "(Ljava/lang/String;Ljava/lang/String;[B)[B") == 0) {
        const char* k = (argc > 0) ? argv[0] : "";
        const char* iv = (argc > 1) ? argv[1] : "";
        int blen = 0;
        unsigned char* raw = hex2bytes((argc > 2) ? argv[2] : "", &blen);
        BytesObj* inp = (BytesObj*)calloc(1, sizeof(BytesObj));
        inp->data = raw; inp->len = blen;
        jbyteArray v = ((jbyteArray(*)(JNIEnv*, jclass, jstring, jstring, jbyteArray))fn)(
            env, (jclass)0x1, (jstring)newStr(k), (jstring)newStr(iv), (jbyteArray)inp);
        if (!v) printf("ERR 返回 NULL\n");
        else print_hex(((BytesObj*)v)->data, ((BytesObj*)v)->len);
    } else {
        printf("ERR 未支持的签名 %s\n", sig);
    }
}

static struct JNINativeInterface g_env;
static struct JNIInvokeInterface g_vmTable;
/* C++ 编译的 .so 里 JNIEnv 是 _JNIEnv*：首字段才是函数表指针。
   直接传 &g_env 会让它把函数表当 NULL 解引用（实测 fault addr 0x30 = FindClass 的槽位）。 */
struct __JNIEnvWrap { const struct JNINativeInterface* functions; };
static struct __JNIEnvWrap g_envWrap;

int main(int argc, char** argv) {
    g_log = fopen(getenv("JNIHOST_LOG") ? getenv("JNIHOST_LOG") : "/tmp/jnihost.log", "w");
    LOGF("[jnihost] 启动 argc=%d\n", argc);
    /* JavaVM 的接口表只填最常用的几个，其余留空 */
    g_vmTable.reserved0 = NULL; g_vmTable.reserved1 = NULL; g_vmTable.reserved2 = NULL;
    g_vmTable.DestroyJavaVM = NULL;
    g_vmTable.AttachCurrentThread = NULL;
    g_vmTable.DetachCurrentThread = NULL;
    g_vmTable.GetEnv = NULL;
    g_vmTable.AttachCurrentThreadAsDaemon = NULL;
    g_vm = (JavaVM*)&g_vmTable;

    memset(&g_env, 0, sizeof(g_env));
    g_env.GetVersion = impl_GetVersion;
    g_env.FindClass = impl_FindClass;
    g_env.GetObjectClass = impl_GetObjectClass;
    g_env.Throw = impl_Throw;
    g_env.ThrowNew = impl_ThrowNew;
    g_env.ExceptionOccurred = impl_ExceptionOccurred;
    g_env.ExceptionClear = impl_ExceptionClear;
    g_env.ExceptionDescribe = impl_ExceptionDescribe;
    g_env.FatalError = impl_FatalError;
    g_env.NewGlobalRef = impl_NewGlobalRef;
    g_env.DeleteGlobalRef = impl_DeleteGlobalRef;
    g_env.NewLocalRef = impl_NewLocalRef;
    g_env.DeleteLocalRef = impl_DeleteLocalRef;
    g_env.IsSameObject = impl_IsSameObject;
    g_env.GetMethodID = impl_GetMethodID;
    g_env.GetStaticMethodID = impl_GetStaticMethodID2;
    g_env.CallStaticObjectMethod = impl_CallStaticObjectMethod;
    g_env.ExceptionCheck = impl_ExceptionCheck;
    g_env.NewStringUTF = impl_NewStringUTF;
    g_env.GetStringLength = impl_GetStringLength;
    g_env.GetStringUTFLength = impl_GetStringUTFLength;
    g_env.GetStringUTFChars = impl_GetStringUTFChars;
    g_env.ReleaseStringUTFChars = impl_ReleaseStringUTFChars;
    g_env.GetStringUTFRegion = impl_GetStringUTFRegion;
    g_env.NewByteArray = impl_NewByteArray;
    g_env.GetArrayLength = impl_GetArrayLength;
    g_env.GetByteArrayElements = impl_GetByteArrayElements;
    g_env.ReleaseByteArrayElements = impl_ReleaseByteArrayElements;
    g_env.GetByteArrayRegion = impl_GetByteArrayRegion;
    g_env.SetByteArrayRegion = impl_SetByteArrayRegion;
    g_env.RegisterNatives = impl_RegisterNatives;
    g_env.UnregisterNatives = impl_UnregisterNatives;
    g_env.GetJavaVM = impl_GetJavaVM;
    g_env.MonitorEnter = impl_MonitorEnter;
    g_env.MonitorExit = impl_MonitorExit;
    g_env.GetPrimitiveArrayCritical = impl_GetPrimitiveArrayCritical;
    g_env.ReleasePrimitiveArrayCritical = impl_ReleasePrimitiveArrayCritical;

    /* 先把所有空槽位填成日志桩：壳调到哪个未实现函数，stderr 会点名 */
    for (int _i = 0; _i < 233; _i++) {
        void** slot = ((void**)&g_env) + _i;
        if (*slot == NULL) *slot = jni_stub_table[_i];
    }

    g_envWrap.functions = &g_env;
    JNIEnv* env = (JNIEnv*)&g_envWrap;

    if (argc < 2) {
        fprintf(stderr, "用法: jnihost <libxxx.so> [--dump]\n");
        return 64;
    }

    void* h = dlopen(argv[1], RTLD_NOW);
    if (!h) { LOGF("[jnihost] dlopen 失败: %s\n", dlerror()); return 2; }
    LOGF("[jnihost] dlopen OK: %s\n", argv[1]);

    void (*reg)(JNIEnv*, jclass) =
        (void (*)(JNIEnv*, jclass))dlsym(h, "Java_com_github_catvod_utils_FishNative_register");
    if (!reg) { LOGF("[jnihost] 缺 register 导出: %s\n", dlerror()); return 3; }

    reg(env, (jclass)0x1);
    LOGF("[jnihost] 注册完成，方法数 = %d\n", g_methodCount);

    int dumpOnly = (argc > 2 && strcmp(argv[2], "--dump") == 0);
    /* 先把手里的方法表打出来 */
    for (int i = 0; i < g_methodCount; i++)
        LOGF("  [%02d] %s %s @ %p\n", i, g_methods[i].name, g_methods[i].signature, g_methods[i].fnPtr);
    LOGF("[jnihost] dump 完成\n");
    if (dumpOnly) return 0;

    printf("READY methods=%d\n", g_methodCount);
    fflush(stdout);

    char line[65536];
    while (fgets(line, sizeof(line), stdin)) {
        size_t n = strlen(line);
        while (n && (line[n-1] == '\n' || line[n-1] == '\r')) line[--n] = 0;
        if (n == 0) continue;
        if (strcmp(line, "QUIT") == 0) break;
        if (strcmp(line, "LIST") == 0) {
            for (int i = 0; i < g_methodCount; i++)
                printf("M %s %s\n", g_methods[i].name, g_methods[i].signature);
            printf("END\n"); fflush(stdout);
            continue;
        }
        /* CALL <index> <arg...>：arg 形如 s:文本 / b:hex / i:123 / z:0|1 */
        if (strncmp(line, "CALL ", 5) == 0) {
            char* p = line + 5;
            char* nameOrIdx = p;
            char* sp = strchr(p, ' ');
            if (sp) { *sp = 0; p = sp + 1; } else { p += strlen(p); }
            int idx = -1;
            for (int i = 0; i < g_methodCount; i++)
                if (strcmp(g_methods[i].name, nameOrIdx) == 0) { idx = i; break; }
            if (idx < 0) idx = atoi(nameOrIdx);
            if (idx < 0 || idx >= g_methodCount) { printf("ERR bad method\n"); fflush(stdout); continue; }
            char* args[8]; int argc = 0; char* save = NULL;
            for (char* t = strtok_r(p, " ", &save); t && argc < 8; t = strtok_r(NULL, " ", &save))
                args[argc++] = t;
            printf("BEGIN\n");
            do_call(env, idx, args, argc);
            printf("END\n");
            fflush(stdout);
            continue;
        }
        printf("ERR unknown command\n");
        fflush(stdout);
    }
    return 0;
}
