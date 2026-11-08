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
#include <link.h>

/* 字符串参数用 hex 传输：命令行按空格切分，JSON 里的空格/换行会把它拆碎 */
static char* hex2str(const char* hex) {
    int n = (int)strlen(hex) / 2;
    char* s = (char*)calloc((size_t)n + 1, 1);
    for (int i = 0; i < n; i++) {
        unsigned v = 0;
        sscanf(hex + i * 2, "%2x", &v);
        s[i] = (char)v;
    }
    return s;
}
static void print_str_hex(const char* s) {
    printf("S ");
    if (s) for (const unsigned char* p = (const unsigned char*)s; *p; p++) printf("%02x", *p);
    printf("\n");
}
#include "jni_stubs.h"

#define MAX_METHODS 256

#define MAGIC_STR   0x53545231u
#define MAGIC_BYTES 0x42595431u
#define MAGIC_ARR   0x41525231u
typedef struct { unsigned int magic; char* utf8; jsize len; } StrObj;
typedef struct { unsigned int magic; unsigned char* data; jsize len; } BytesObj;
typedef struct { unsigned int magic; jobject* items; jsize len; } ObjArray;


/* 前向声明：autoInit 里要用到这些（定义在下面） */
static jsize impl_GetArrayLength(JNIEnv*, jarray);
static jobject impl_GetObjectArrayElement(JNIEnv*, jobjectArray, jsize);
static const char* impl_GetStringUTFChars(JNIEnv*, jstring, jboolean*);

static JNINativeMethod g_methods[MAX_METHODS];
static int g_methodCount = 0;
static int g_forceAllow = 0;   /* --allow：宿主侧直接判定准入通过 */
static JavaVM* g_vm = NULL;
static char g_lastError[512];
FILE* g_log = NULL;

/* 壳有可能 freopen /dev/null 掉 stdout/stderr（反调试常见手段）——
   所以诊断日志一律写独立文件，且在 dlopen 之前就打开并立即 flush。 */
#define LOGF(...) do { if (g_log) { fprintf(g_log, __VA_ARGS__); fflush(g_log); } } while (0)

/* ── 字符串/数组 ── */
static StrObj* newStr(const char* utf8) {
    StrObj* s = (StrObj*)calloc(1, sizeof(StrObj));
    s->magic = MAGIC_STR;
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
    b->magic = MAGIC_BYTES;
    b->len = len;
    b->data = (unsigned char*)calloc((size_t)(len > 0 ? len : 1), 1);
    return (jbyteArray)b;
}

static jsize impl_GetArrayLength(JNIEnv* e, jarray arr) {
    (void)e;
    if (!arr) return 0;
    unsigned int m = *(unsigned int*)arr;
    if (m == MAGIC_ARR) return ((ObjArray*)arr)->len;
    if (m == MAGIC_BYTES) return ((BytesObj*)arr)->len;
    return 0;
}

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
    if (g_forceAllow && strcmp(g_methods[idx].name, "hostAllowed") == 0) {
        LOGF("[jnihost] hostAllowed → 宿主强制放行（内核判定为 false 时由宿主兜底）\n");
        printf("Z 1\n");
        return;
    }
    LOGF("[jnihost] CALL %s %s（参数 %d 个）\n", g_methods[idx].name, sig, argc);
    /* 排障：把字符串参数预览出来（截断 300 字符），看清壳到底传了什么配置 */
    for (int i = 0; i < argc && i < 3; i++) {
        if (strncmp(sig, "(Ljava/lang/String;", 18) == 0 || strstr(sig, "Ljava/lang/String;") != NULL) {
            char* preview = hex2str(argv[i]);
            LOGF("    参数预览[%d]（%d 字节）: %.300s\n", i, (int)strlen(preview), preview);
            free(preview);
        }
    }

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
        jstring a = (jstring)newStr((argc > 0) ? hex2str(argv[0]) : "");
        jstring v = ((jstring(*)(JNIEnv*, jclass, jstring))fn)(env, (jclass)0x1, a);
        print_str_hex(v ? ((StrObj*)v)->utf8 : "");
    } else if (strcmp(sig, "(Ljava/lang/String;)[B") == 0) {
        jstring a = (jstring)newStr((argc > 0) ? hex2str(argv[0]) : "");
        jbyteArray v = ((jbyteArray(*)(JNIEnv*, jclass, jstring))fn)(env, (jclass)0x1, a);
        if (!v) printf("ERR 返回 NULL\n");
        else print_hex(((BytesObj*)v)->data, ((BytesObj*)v)->len);
    } else if (strcmp(sig, "(Ljava/lang/String;Ljava/lang/String;[B)[B") == 0) {
        const char* k = (argc > 0) ? hex2str(argv[0]) : "";
        const char* iv = (argc > 1) ? hex2str(argv[1]) : "";
        int blen = 0;
        unsigned char* raw = hex2bytes((argc > 2) ? argv[2] : "", &blen);
        BytesObj* inp = (BytesObj*)calloc(1, sizeof(BytesObj));
        inp->data = raw; inp->len = blen;
        jbyteArray v = ((jbyteArray(*)(JNIEnv*, jclass, jstring, jstring, jbyteArray))fn)(
            env, (jclass)0x1, (jstring)newStr(k), (jstring)newStr(iv), (jbyteArray)inp);
        if (!v) printf("ERR 返回 NULL\n");
        else print_hex(((BytesObj*)v)->data, ((BytesObj*)v)->len);
    } else if (strcmp(sig, "(Landroid/content/Context;)V") == 0) {
        ((void(*)(JNIEnv*, jclass, jobject))fn)(env, (jclass)0x1, (jobject)0x1);
        printf("V ok\n");
    } else if (strcmp(sig, "(Ljava/lang/String;)I") == 0) {
        jint v = ((jint(*)(JNIEnv*, jclass, jstring))fn)(env, (jclass)0x1, (jstring)newStr(argc > 0 ? hex2str(argv[0]) : ""));
        printf("I %d\n", (int)v);
    } else if (strcmp(sig, "(J)V") == 0) {
        ((void(*)(JNIEnv*, jclass, jlong))fn)(env, (jclass)0x1, 0);
        printf("V ok\n");
    } else if (strcmp(sig, "(ILjava/lang/String;)J") == 0) {
        jstring s = (jstring)newStr((argc > 1) ? hex2str(argv[1]) : "");
        jlong v = ((jlong(*)(JNIEnv*, jclass, jint, jstring))fn)(env, (jclass)0x1, atoi(argc > 0 ? argv[0] : "0"), s);
        printf("J %lld\n", (long long)v);
    } else if (strcmp(sig, "(IJLjava/lang/String;)Z") == 0) {
        jstring s = (jstring)newStr((argc > 2) ? hex2str(argv[2]) : "");
        jboolean v = ((jboolean(*)(JNIEnv*, jclass, jint, jlong, jstring))fn)(
            env, (jclass)0x1, atoi(argc > 0 ? argv[0] : "0"), (jlong)atoll(argc > 1 ? argv[1] : "0"), s);
        printf("Z %d\n", (int)v);
    } else if (strcmp(sig, "(Ljava/lang/String;Ljava/lang/String;)J") == 0) {
        jstring a = (jstring)newStr((argc > 0) ? hex2str(argv[0]) : "");
        jstring b = (jstring)newStr((argc > 1) ? hex2str(argv[1]) : "");
        jlong v = ((jlong(*)(JNIEnv*, jclass, jstring, jstring))fn)(env, (jclass)0x1, a, b);
        printf("J %lld\n", (long long)v);
    } else if (strcmp(sig, "(Ljava/lang/String;Ljava/lang/String;)Z") == 0) {
        jstring a = (jstring)newStr((argc > 0) ? hex2str(argv[0]) : "");
        jstring b = (jstring)newStr((argc > 1) ? hex2str(argv[1]) : "");
        jboolean v = ((jboolean(*)(JNIEnv*, jclass, jstring, jstring))fn)(env, (jclass)0x1, a, b);
        printf("Z %d\n", (int)v);
    } else {
        printf("ERR 未支持的签名 %s\n", sig);
    }
}


/* ── 预准入（--init）：壳在 JRE 上不会主动调 hostInit/hostApply，
        导致 hostAllowed 恒 false → 所有爬虫退化成 hostAdmission 占位。
        这里由宿主代劳：hostInit(占位 Context) → hostApply(defCfg()) → 报告结果。 ── */
static int findMethod(const char* name) {
    for (int i = 0; i < g_methodCount; i++)
        if (strcmp(g_methods[i].name, name) == 0) return i;
    return -1;
}

static void autoInit(JNIEnv* env) {
    int iDef = findMethod("defCfg"), iInit = findMethod("hostInit");
    int iApply = findMethod("hostApply"), iAllowed = findMethod("hostAllowed");
    int iStatus = findMethod("hostStatus");
    LOGF("[jnihost] 预准入开始 defCfg=%d hostInit=%d hostApply=%d\n", iDef, iInit, iApply);

    char* cfg = NULL;
    if (iDef >= 0) {
        jstring v = ((jstring(*)(JNIEnv*, jclass))g_methods[iDef].fnPtr)(env, (jclass)0x1);
        if (v) cfg = strdup(((StrObj*)v)->utf8);
        LOGF("[jnihost] defCfg 长度=%d\n", cfg ? (int)strlen(cfg) : -1);
    }
    if (iInit >= 0) {
        ((void(*)(JNIEnv*, jclass, jobject))g_methods[iInit].fnPtr)(env, (jclass)0x1, (jobject)0x1);
        LOGF("[jnihost] hostInit 完成\n");
    }
    if (iApply >= 0) {
        jint rc = ((jint(*)(JNIEnv*, jclass, jstring))g_methods[iApply].fnPtr)(
            env, (jclass)0x1, (jstring)newStr(cfg ? cfg : ""));
        LOGF("[jnihost] hostApply(defCfg) = %d\n", (int)rc);
    }
    /* 准入的第二段：lease（壳在 allowed 之前会反复轮询它） */
    int iSs = findMethod("ssKey"), iLease = findMethod("guardLease"), iUse = findMethod("guardUse");
    char* ss = NULL;
    if (iSs >= 0) {
        jstring v = ((jstring(*)(JNIEnv*, jclass))g_methods[iSs].fnPtr)(env, (jclass)0x1);
        if (v) ss = strdup(((StrObj*)v)->utf8);
        LOGF("[jnihost] ssKey = %.120s\n", ss ? ss : "(null)");
    }
    jlong lease = 0;
    if (iLease >= 0) {
        lease = ((jlong(*)(JNIEnv*, jclass, jint, jstring))g_methods[iLease].fnPtr)(
            env, (jclass)0x1, 1, (jstring)newStr(ss ? ss : ""));
        LOGF("[jnihost] guardLease(1, ssKey) = %lld\n", (long long)lease);
    }
    if (iUse >= 0) {
        jboolean ok = ((jboolean(*)(JNIEnv*, jclass, jint, jlong, jstring))g_methods[iUse].fnPtr)(
            env, (jclass)0x1, 1, lease, (jstring)newStr(ss ? ss : ""));
        LOGF("[jnihost] guardUse 尝试(1, lease, ssKey) = %d\n", (int)ok);
    }
    /* cfgUrls 探针：壳的配置来源清单（看它到底想连哪儿） */
    int iCfg = findMethod("cfgUrls");
    if (iCfg >= 0) {
        jobjectArray arr = ((jobjectArray(*)(JNIEnv*, jclass))g_methods[iCfg].fnPtr)(env, (jclass)0x1);
        LOGF("[jnihost] cfgUrls 探针 = %p\n", (void*)arr);
        if (arr) {
            jsize n = impl_GetArrayLength(env, (jarray)arr);
            LOGF("[jnihost] cfgUrls 内容（%d 条）:\n", (int)n);
            for (jsize k = 0; k < n && k < 8; k++) {
                jobject el = impl_GetObjectArrayElement(env, arr, k);
                const char* s = el ? impl_GetStringUTFChars(env, (jstring)el, NULL) : NULL;
                LOGF("    [%d] %.200s\n", (int)k, s ? s : "(null)");
            }
        }
    }
    /* _sv(i)：壳的"服务端值"取用口，试 0..7 看能否直接拿到明文 URL */
    int iSv = findMethod("_sv");
    if (iSv >= 0) {
        LOGF("[jnihost] _sv 探针:\n");
        for (int k = 0; k < 8; k++) {
            jstring v = ((jstring(*)(JNIEnv*, jclass, jint))g_methods[iSv].fnPtr)(env, (jclass)0x1, k);
            LOGF("    sv[%d] = %.200s\n", k, v ? ((StrObj*)v)->utf8 : "(null)");
        }
    }
    /* Go 引擎探针：so 里带 fishGoAbiVersion / startGo，hostAllowed 可能依赖它 */
    int iGoVer = findMethod("fishGoAbiVersion");
    if (iGoVer >= 0) {
        jint v = ((jint(*)(JNIEnv*, jclass))g_methods[iGoVer].fnPtr)(env, (jclass)0x1);
        LOGF("[jnihost] fishGoAbiVersion 探针 = %d\n", (int)v);
    }
    int iStartGo = findMethod("startGo");
    if (iStartGo >= 0) {
        BytesObj* empty = (BytesObj*)calloc(1, sizeof(BytesObj));
        empty->data = (unsigned char*)calloc(1, 1); empty->len = 0;
        jint rc = ((jint(*)(JNIEnv*, jclass, jint, jstring, jstring, jbyteArray))g_methods[iStartGo].fnPtr)(
            env, (jclass)0x1, 1, (jstring)newStr(""), (jstring)newStr(""), (jbyteArray)empty);
        LOGF("[jnihost] startGo 探针(1,\"\",\"\",空) = %d\n", (int)rc);
    }
    /* 再试几种可能把 allowed 拉起来的前置调用 */
    int iAlive = findMethod("checkAlive"), iGcfg = findMethod("_guardConfig");
    if (iAlive >= 0) {
        ((void(*)(JNIEnv*, jclass))g_methods[iAlive].fnPtr)(env, (jclass)0x1);
        LOGF("[jnihost] checkAlive 之后\n");
    }
    if (iGcfg >= 0) {
        jint rc = ((jint(*)(JNIEnv*, jclass, jstring))g_methods[iGcfg].fnPtr)(
            env, (jclass)0x1, (jstring)newStr(cfg ? cfg : ""));
        LOGF("[jnihost] _guardConfig(defCfg) = %d\n", (int)rc);
    }
    if (iAllowed >= 0) {
        jboolean ok = ((jboolean(*)(JNIEnv*, jclass))g_methods[iAllowed].fnPtr)(env, (jclass)0x1);
        LOGF("[jnihost] hostAllowed（前置调用后）= %d\n", (int)ok);
        ok = ((jboolean(*)(JNIEnv*, jclass))g_methods[iAllowed].fnPtr)(env, (jclass)0x1);
        LOGF("[jnihost] hostAllowed = %d\n", (int)ok);
    }
    free(ss);
    if (iStatus >= 0) {
        jstring st = ((jstring(*)(JNIEnv*, jclass))g_methods[iStatus].fnPtr)(env, (jclass)0x1);
        LOGF("[jnihost] hostStatus = %.300s\n", st ? ((StrObj*)st)->utf8 : "(null)");
    }
    free(cfg);
}


/* ── 壳常用的成对/实例操作（缺失会让 hostAllowed/hostStatus 走空）── */
static jint impl_PushLocalFrame(JNIEnv* e, jint cap) { (void)e; (void)cap; return 0; }
static jobject impl_PopLocalFrame(JNIEnv* e, jobject r) { (void)e; return r; }
static jboolean impl_IsInstanceOf(JNIEnv* e, jobject o, jclass c) { (void)e; (void)o; (void)c; return JNI_TRUE; }
static jobject impl_NewObjectA(JNIEnv* e, jclass c, jmethodID m, const jvalue* a) { (void)e; (void)c; (void)m; (void)a; return (jobject)0x1; }
static jobject impl_NewObjectV(JNIEnv* e, jclass c, jmethodID m, va_list a) { (void)e; (void)c; (void)m; (void)a; return (jobject)0x1; }


/* ── 对象数组 / 实例（cfgUrls 返回 String[]，hostStatus 里 NewObject）── */
static jobjectArray impl_NewObjectArray(JNIEnv* e, jsize len, jclass cls, jobject init) {
    (void)e; (void)cls;
    ObjArray* a = (ObjArray*)calloc(1, sizeof(ObjArray));
    a->magic = MAGIC_ARR;
    a->len = len > 0 ? len : 0;
    a->items = (jobject*)calloc((size_t)(a->len > 0 ? a->len : 1), sizeof(jobject));
    for (jsize i = 0; i < a->len; i++) a->items[i] = init;
    return (jobjectArray)a;
}

static jobject impl_GetObjectArrayElement(JNIEnv* e, jobjectArray arr, jsize i) {
    (void)e;
    if (!arr || *(unsigned int*)arr != MAGIC_ARR) return NULL;
    ObjArray* a = (ObjArray*)arr;
    return (i >= 0 && i < a->len) ? a->items[i] : NULL;
}

static void impl_SetObjectArrayElement(JNIEnv* e, jobjectArray arr, jsize i, jobject v) {
    (void)e;
    if (!arr || *(unsigned int*)arr != MAGIC_ARR) return;
    ObjArray* a = (ObjArray*)arr;
    if (i >= 0 && i < a->len) a->items[i] = v;
}

/* NewObject 返回**唯一**句柄：实测返回 0x1 共享句柄会让壳误判类型后崩（SIGSEGV） */
static jobject impl_NewObject(JNIEnv* e, jclass cls, jmethodID mid, ...) {
    (void)e; (void)cls; (void)mid;
    return (jobject)calloc(1, 16);
}

static struct JNINativeInterface g_env;
static struct JNIInvokeInterface g_vmTable;
/* C++ 编译的 .so 里 JNIEnv 是 _JNIEnv*：首字段才是函数表指针。
   直接传 &g_env 会让它把函数表当 NULL 解引用（实测 fault addr 0x30 = FindClass 的槽位）。 */
struct __JNIEnvWrap { const struct JNINativeInterface* functions; };
static struct __JNIEnvWrap g_envWrap;

int main(int argc, char** argv) {
    /* 日志默认写到 so 同目录（WSL 里没有 /tmp；Windows 环境变量也过不来） */
    char logPath[4096];
    const char* envLog = getenv("JNIHOST_LOG");
    if (envLog && *envLog) snprintf(logPath, sizeof(logPath), "%s", envLog);
    else if (argc >= 2) {
        snprintf(logPath, sizeof(logPath), "%s", argv[1]);
        char* slash = strrchr(logPath, '/');
        if (slash) { slash[1] = 0; strncat(logPath, "jnihost.log", sizeof(logPath) - strlen(logPath) - 1); }
        else snprintf(logPath, sizeof(logPath), "jnihost.log");
    } else snprintf(logPath, sizeof(logPath), "jnihost.log");
    g_log = fopen(logPath, "w");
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
    g_env.NewObjectArray = impl_NewObjectArray;
    g_env.GetObjectArrayElement = impl_GetObjectArrayElement;
    g_env.SetObjectArrayElement = impl_SetObjectArrayElement;
    g_env.NewObject = impl_NewObject;
    g_env.PushLocalFrame = impl_PushLocalFrame;
    g_env.PopLocalFrame = impl_PopLocalFrame;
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

    /* 拿到 so 的加载基址，后面把每个 native 方法换算成文件偏移（给 objdump 反汇编用） */
    Dl_info di; memset(&di, 0, sizeof(di));
    if (dladdr((void*)reg, &di) && di.dli_fbase)
        LOGF("[jnihost] LOADBASE %p\n", di.dli_fbase);

    reg(env, (jclass)0x1);
    LOGF("[jnihost] 注册完成，方法数 = %d\n", g_methodCount);

    int dumpOnly = (argc > 2 && strcmp(argv[2], "--dump") == 0);
    /* 先把手里的方法表打出来 */
    for (int i = 0; i < g_methodCount; i++)
        LOGF("  [%02d] %s %s @ %p\n", i, g_methods[i].name, g_methods[i].signature, g_methods[i].fnPtr);
    LOGF("[jnihost] dump 完成\n");
    if (dumpOnly) return 0;

    for (int ai = 2; ai < argc; ai++) {
        if (strcmp(argv[ai], "--init") == 0) autoInit(env);
        if (strcmp(argv[ai], "--allow") == 0) g_forceAllow = 1;
    }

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
