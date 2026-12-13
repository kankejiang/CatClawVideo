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
#include <unistd.h>
#include <stdint.h>
#include <link.h>
#include <pthread.h>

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

static char g_lastInstId[256];   /* GetMethodID 记录的方法名+签名 */
static JNINativeMethod g_methods[MAX_METHODS];
static int g_methodCount = 0;
static int g_forceAllow = 0;
static char g_statusOverride[4096];   /* --status <hex>：宿主直接给 hostStatus 一个值 */   /* --allow：宿主侧直接判定准入通过 */
static JavaVM* g_vm = NULL;
static char g_lastError[512];
FILE* g_log = NULL;
/* guest 的 /init 把 jnihost.log 留在内存盘里，guest 一销毁就没了 ——
   诊断时根本拿不到。ttyAMA0 是 console 串口（RPC 走的是 ttyAMA1，两者独立），
   所以这里额外开一路 console 日志，宿主能直接从 arm_console.log 读到。 */
FILE* g_console = NULL;

/* 壳有可能 freopen /dev/null 掉 stdout/stderr（反调试常见手段）——
   所以诊断日志一律写独立文件，且在 dlopen 之前就打开并立即 flush。 */
/* console 串口在 921600 下，高频日志会被内核 tty 缓冲丢掉整行（实测 cfgUrls 的
   5 条 URL、_sv 的 8 行全丢了）。这里给 console 那一路加个小节流，保证行不丢。 */
#define LOGF(...) do { \
    if (g_log) { fprintf(g_log, __VA_ARGS__); fflush(g_log); } \
    if (g_console) { fprintf(g_console, __VA_ARGS__); fflush(g_console); usleep(3000); } \
} while (0)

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
static jclass impl_FindClass(JNIEnv* e, const char* name) {
    (void)e;
    LOGF("[jnihost] FindClass(%s)\n", name ? name : "?");
    return (jclass)0x1;
}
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
    (void)e; (void)c;
    LOGF("[jnihost] GetMethodID(%s%s)\n", n ? n : "?", s ? s : "?");
    (void)e; (void)c;
    snprintf(g_lastInstId, sizeof(g_lastInstId), "%s%s", n ? n : "?", s ? s : "?");
    return (jmethodID)0x1;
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
static char g_lastCtorSig[128];   /* 最近一次 GetMethodID 的签名，用来判断 NewObject 要造什么 */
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
    /* 壳自己调 hostInit 之后补一次 apply：实测壳只 init 不 apply，hostStatus 就永远是 null */
    if (strcmp(g_methods[idx].name, "hostInit") == 0) {
        ((void(*)(JNIEnv*, jclass, jobject))g_methods[idx].fnPtr)(env, (jclass)0x1, (jobject)0x1);
        int iDef = -1, iApp = -1;
        for (int i = 0; i < g_methodCount; i++) {
            if (!strcmp(g_methods[i].name, "defCfg")) iDef = i;
            if (!strcmp(g_methods[i].name, "hostApply")) iApp = i;
        }
        if (iDef >= 0 && iApp >= 0) {
            jstring cfg = ((jstring(*)(JNIEnv*, jclass))g_methods[iDef].fnPtr)(env, (jclass)0x1);
            jint rc = ((jint(*)(JNIEnv*, jclass, jstring))g_methods[iApp].fnPtr)(env, (jclass)0x1, cfg);
            LOGF("[jnihost] 壳自己调 hostInit 之后补一次 apply = %d\n", (int)rc);
        }
        printf("V ok\n");
        return;
    }
    if (g_statusOverride[0] && strcmp(g_methods[idx].name, "hostStatus") == 0) {
        if (strcmp(g_statusOverride, "auto") == 0) {
            /* auto：直接把 defCfg 当状态回给壳（实验用） */
            for (int i = 0; i < g_methodCount; i++) {
                if (strcmp(g_methods[i].name, "defCfg") == 0) {
                    jstring v = ((jstring(*)(JNIEnv*, jclass))g_methods[i].fnPtr)(env, (jclass)0x1);
                    printf("S %s\n", v ? ((StrObj*)v)->utf8 : "");
                    return;
                }
            }
        }
        printf("S %s\n", g_statusOverride);
        return;
    }
    /* 闸门三连里 y() 的候选就是 _guardReady：宿主侧一并放行，看能否推进 */
    if (g_forceAllow && strcmp(g_methods[idx].name, "_guardReady") == 0) {
        LOGF("[jnihost] _guardReady → 宿主强制放行\n");
        printf("Z 1\n");
        return;
    }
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
    } else if (strcmp(sig, "(ILjava/lang/String;)J") == 0) {
        /* ILEASE：(int, String) -> long —— guardLease / guardUse 就这个签名 */
        int iv = (argc > 1) ? (int)strtol(argv[0], NULL, 0) : 0;
        char* sv = (argc > 2) ? hex2str(argv[1]) : strdup("");
        jstring js = impl_NewStringUTF(env, sv);
        jlong v = ((jlong(*)(JNIEnv*, jclass, jint, jstring))fn)(env, (jclass)0x1, (jint)iv, js);
        printf("J %lld\n", (long long)v);
        free(sv);
    } else if (strcmp(sig, "(I)J") == 0) {
        int iv = (argc > 1) ? (int)strtol(argv[0], NULL, 0) : 0;
        jlong v = ((jlong(*)(JNIEnv*, jclass, jint))fn)(env, (jclass)0x1, (jint)iv);
        printf("J %lld\n", (long long)v);
    } else if (strcmp(sig, "([B[B[B)[B") == 0) {
        /* AESDEC-3ARR：数据/密钥/IV 三个字节数组，返回字节数组（参数均为 hex） */
        if (argc < 3) {
            printf("ERR 需要 3 个 hex 参数\n");
        } else {
            jbyteArray arrs[3];
            for (int k = 0; k < 3; k++) {
                int blen = 0;
                unsigned char* buf = hex2bytes(argv[k], &blen);
                jbyteArray a = impl_NewByteArray(env, (jsize)blen);
                impl_SetByteArrayRegion(env, a, 0, (jsize)blen, (const jbyte*)buf);
                arrs[k] = a;
                free(buf);
            }
            jobject r = ((jobject(*)(JNIEnv*, jclass, jbyteArray, jbyteArray, jbyteArray))fn)(env, (jclass)0x1, arrs[0], arrs[1], arrs[2]);
            if (!r) {
                printf("ERR 返回 NULL\n");
            } else {
                int olen = 0;
                int t = *(int*)r;
                if (t == 0x0aabccdd || 1) {
                    unsigned char* p2 = (unsigned char*)r;
                    printf("B ");
                    for (int i = 0; i < 64; i++) printf("%02x", p2[i]);
                    printf("\n");
                }
                (void)olen;
            }
        }
    } else if (strcmp(sig, "()[Ljava/lang/String;") == 0) {
        /* 字符串数组：逐项打印 E <hex> */
        jobjectArray arr = ((jobjectArray(*)(JNIEnv*, jclass))fn)(env, (jclass)0x1);
        if (!arr || *(unsigned int*)arr != MAGIC_ARR) {
            printf("ERR 返回 NULL\n");
        } else {
            ObjArray* a = (ObjArray*)arr;
            for (jsize i = 0; i < a->len; i++) {
                StrObj* s = (StrObj*)a->items[i];
                printf("E %s\n", (s && s->magic == MAGIC_STR && s->utf8) ? s->utf8 : "");
            }
        }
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
        LOGF("[jnihost] defCfg 长度=%d 内容=%s\n", cfg ? (int)strlen(cfg) : -1, cfg ? cfg : "(null)");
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
            /* 串口下多行容易被 tty 缓冲丢掉整行，这里合并成一行输出 */
            char cfgLine[4096];
            int cfgPos = snprintf(cfgLine, sizeof cfgLine, "[jnihost] cfgUrls(%d)=", (int)n);
            for (jsize k = 0; k < n && k < 8 && cfgPos < (int)sizeof(cfgLine) - 64; k++) {
                jobject el = impl_GetObjectArrayElement(env, arr, k);
                const char* s = el ? impl_GetStringUTFChars(env, (jstring)el, NULL) : NULL;
                cfgPos += snprintf(cfgLine + cfgPos, sizeof(cfgLine) - cfgPos, "[%d]%s |", (int)k, s ? s : "(null)");
            }
            LOGF("%s\n", cfgLine);
        }
    }
    /* _sv(i)：壳的"服务端值"取用口，试 0..7 看能否直接拿到明文 URL */
    int iSv = findMethod("_sv");
    if (iSv >= 0) {
        char svLine[4096];
        int svPos = snprintf(svLine, sizeof svLine, "[jnihost] _sv=");
        for (int k = 0; k < 8 && svPos < (int)sizeof(svLine) - 64; k++) {
            jstring v = ((jstring(*)(JNIEnv*, jclass, jint))g_methods[iSv].fnPtr)(env, (jclass)0x1, k);
            svPos += snprintf(svLine + svPos, sizeof(svLine) - svPos, "[%d]%s |", k,
                              v ? ((StrObj*)v)->utf8 : "(null)");
        }
        LOGF("%s\n", svLine);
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
    /* 实测壳会用 new String(byte[], "UTF-8") 把原生结果拼成 Java 字符串
       （日志里能看到 GetMethodID(<init>([BLjava/lang/String;)V)）。
       以前一律返回一个清零的 16 字节块，壳拿到的"字符串"是垃圾。 */
    if (strncmp(g_lastCtorSig, "<init>([BLjava/lang/String;)V", 28) == 0) {
        va_list ap; va_start(ap, mid);
        jbyteArray arr = va_arg(ap, jbyteArray);
        const char* cs = va_arg(ap, const char*);
        va_end(ap);
        if (arr && *(unsigned int*)arr == MAGIC_BYTES) {
            BytesObj* b = (BytesObj*)arr;
            char* buf = (char*)calloc((size_t)b->len + 1, 1);
            memcpy(buf, b->data, (size_t)b->len);
            StrObj* s = (StrObj*)calloc(1, sizeof(StrObj));
            s->magic = MAGIC_STR;
            s->utf8 = buf;
            s->len = (jsize)b->len;
            LOGF("[jnihost] new String([B, %s) -> %d 字节\n", cs ? cs : "?", (int)b->len);
            return (jobject)s;
        }
    }
    return (jobject)calloc(1, 16);
}


/* ── 回调面发现：壳通过 CallObjectMethod 想调 Java 侧什么方法 ── */
static jobject impl_CallObjectMethod(JNIEnv* e, jobject obj, jmethodID mid, ...) {
    (void)e; (void)obj; (void)mid;
    LOGF("[jnihost] 回调请求 CallObjectMethod -> %s（返回 NULL）\n", g_lastInstId);
    return NULL;
}
static jobject impl_CallObjectMethodV(JNIEnv* e, jobject obj, jmethodID mid, va_list a) {
    (void)a; return impl_CallObjectMethod(e, obj, mid);
}
static jobject impl_CallObjectMethodA(JNIEnv* e, jobject obj, jmethodID mid, const jvalue* a) {
    (void)a; return impl_CallObjectMethod(e, obj, mid);
}
static jboolean impl_CallBooleanMethod(JNIEnv* e, jobject obj, jmethodID mid, ...) {
    (void)e; (void)obj; (void)mid;
    LOGF("[jnihost] 回调请求 CallBooleanMethod -> %s（返回 0）\n", g_lastInstId);
    return JNI_FALSE;
}


/* ═══════════════════════════════════════════════════════════════
 * ARM → Java 回调通道
 *
 * 壳（ARM 代码）用 CallObjectMethod 反过来调 Java 侧的方法（首个实测是
 * Context.getFilesDir()）。我们是"半边 JNI"，得把这类调用送回 JRE 执行。
 *
 * 协议（复用同一条 stdio）：
 *   请求  CB <javaId> <方法名+签名> [hex 参数...]
 *   应答  R N | R S <hex> | R I <int> | R Z <0|1> | R O <javaId> | R B <hex>
 * javaId 是 Java 侧的对象句柄；ARM 侧只持有 Token（不透明指针）。
 * ═══════════════════════════════════════════════════════════════ */
typedef struct { int javaId; } Token;

#define MAX_TOKENS 128
static Token* g_tokens[MAX_TOKENS];
static int g_tokenCount = 0;

static Token* tokenNew(int javaId) {
    if (g_tokenCount >= MAX_TOKENS) return NULL;
    Token* t = (Token*)calloc(1, sizeof(Token));
    t->javaId = javaId;
    g_tokens[g_tokenCount++] = t;
    return t;
}

static int tokenId(jobject o) {
    for (int i = 0; i < g_tokenCount; i++) if ((jobject)g_tokens[i] == o) return g_tokens[i]->javaId;
    return 0;   /* 0 = 未知接收者（按 App Context 处理） */
}

/* 发一条回调请求，读一行应答（阻塞） */
static char g_cbReply[8192];
static pthread_mutex_t g_ioLock = PTHREAD_MUTEX_INITIALIZER;
/* 回调线程和主循环都在读 stdin —— 必须互斥，且把抢到的"非应答行"留给主循环 */
static char g_queued[4][4096];
static int g_qHead = 0, g_qTail = 0;
static const char* cbInvoke(int javaId, const char* sig, const char* const* argHex, int argc) {
    printf("CB %d %s", javaId, sig);
    for (int i = 0; i < argc; i++) printf(" %s", argHex[i] ? argHex[i] : "");
    printf("\n");
    fflush(stdout);
    pthread_mutex_lock(&g_ioLock);
    /* 只认 "R " 开头的应答；抢到的命令行走队列，别丢 */
    g_cbReply[0] = 0;
    for (;;) {
        char buf[4096];
        if (!fgets(buf, sizeof(buf), stdin)) { g_cbReply[0] = 0; break; }
        if (strncmp(buf, "R ", 2) == 0 || strcmp(buf, "R\n") == 0) { snprintf(g_cbReply, sizeof(g_cbReply), "%s", buf); break; }
        if (g_qTail - g_qHead < 4) { snprintf(g_queued[g_qTail % 4], sizeof(g_queued[0]), "%s", buf); g_qTail++; }
    }
    pthread_mutex_unlock(&g_ioLock);
    size_t n = strlen(g_cbReply);
    while (n && (g_cbReply[n-1] == '\n' || g_cbReply[n-1] == '\r')) g_cbReply[--n] = 0;
    LOGF("[jnihost] 回调 %s → %s\n", sig, g_cbReply);
    return g_cbReply;
}

static char* tohex(const char* s) {
    if (!s) return strdup("");
    size_t n = strlen(s);
    char* out = (char*)calloc(n * 2 + 1, 1);
    for (size_t i = 0; i < n; i++) sprintf(out + i * 2, "%02x", (unsigned char)s[i]);
    return out;
}

/* 解析签名参数个数（只用于把 variadic 参数取出成 hex） */
static jobject cbCallObject(jobject recv, const char* sig, va_list ap) {
    const char* p = strchr(sig, '(');
    if (!p) return NULL;
    p++;
    const char* argHex[8]; char* owned[8]; int argc = 0;
    while (*p && *p != ')' && argc < 8) {
        if (*p == 'L' || *p == '[') {
            jobject o = va_arg(ap, jobject);
            owned[argc] = strdup(o ? "(obj)" : "(null)");
            argHex[argc] = owned[argc];
            while (*p && *p != ';' && *p != ')') p++;
            if (*p == ';') p++;
        } else if (*p == 'I' || *p == 'Z') {
            int v = va_arg(ap, int);
            owned[argc] = (char*)calloc(24, 1);
            sprintf(owned[argc], "%08x", (unsigned)v);
            argHex[argc] = owned[argc];
            p++;
        } else if (*p == 'J') {
            long long v = va_arg(ap, long long);
            owned[argc] = (char*)calloc(24, 1);
            sprintf(owned[argc], "%016llx", (unsigned long long)v);
            argHex[argc] = owned[argc];
            p++;
        } else { p++; continue; }
        argc++;
    }
    const char* reply = cbInvoke(tokenId(recv), sig, argHex, argc);
    for (int i = 0; i < argc; i++) free(owned[i]);

    if (reply[0] != 'R') return NULL;
    if (reply[1] == 'N') return NULL;                       /* R N */
    if (reply[1] == 'O') {                                  /* R O <javaId> */
        int jid = atoi(reply + 3);
        Token* t = tokenNew(jid);
        return (jobject)t;
    }
    return NULL;
}

static jobject impl_CallObjectMethodCB(JNIEnv* e, jobject obj, jmethodID mid, ...) {
    (void)e; (void)mid;
    va_list ap; va_start(ap, mid);
    jobject r = NULL;
    if (g_lastInstId[0]) r = cbCallObject(obj, g_lastInstId, ap);
    va_end(ap);
    return r;
}


/* 其它返回类型的回调（壳对 File/prefs 这类对象会调 getAbsolutePath/exists/length…） */
static int cbRaw(jobject recv) {
    /* 统一走一次回调，返回原始应答首行 */
    if (!g_lastInstId[0]) return 0;
    cbInvoke(tokenId(recv), g_lastInstId, NULL, 0);
    return 1;
}
static jint impl_CallIntMethodCB(JNIEnv* e, jobject o, jmethodID m, ...) {
    (void)e; (void)m;
    if (!cbRaw(o)) return 0;
    if (g_cbReply[0] == 'R' && g_cbReply[1] == 'I') return (jint)atol(g_cbReply + 3);
    return 0;
}
static jlong impl_CallLongMethodCB(JNIEnv* e, jobject o, jmethodID m, ...) {
    (void)e; (void)m;
    if (!cbRaw(o)) return 0;
    if (g_cbReply[0] == 'R' && g_cbReply[1] == 'I') return (jlong)atoll(g_cbReply + 3);
    return 0;
}
static jboolean impl_CallBooleanMethodCB(JNIEnv* e, jobject o, jmethodID m, ...) {
    (void)e; (void)m;
    if (!cbRaw(o)) return JNI_FALSE;
    if (g_cbReply[0] == 'R' && g_cbReply[1] == 'Z') return g_cbReply[3] == '1' ? JNI_TRUE : JNI_FALSE;
    return JNI_FALSE;
}
static void impl_CallVoidMethodCB(JNIEnv* e, jobject o, jmethodID m, ...) {
    (void)e; (void)m;
    cbRaw(o);
}
/* GetObjectClass：把接收者自己当"类"返回（壳随后用它取方法，tokenId 一致即可） */
static jclass impl_GetObjectClassCB(JNIEnv* e, jobject o) { (void)e; return (jclass)o; }


/* ── hostStatus 取值实验：逐步施加前置动作，看哪一步之后它才有值 ── */
static const char* statusOnce(JNIEnv* env, int idx) {
    if (idx < 0) return "(无该方法)";
    jstring v = ((jstring(*)(JNIEnv*, jclass))g_methods[idx].fnPtr)(env, (jclass)0x1);
    return v ? ((StrObj*)v)->utf8 : "(null)";
}

static void statusProbe(JNIEnv* env) {
    int iInit = findMethod("hostInit"), iApply = findMethod("hostApply");
    int iDef = findMethod("defCfg"), iStatus = findMethod("hostStatus");
    int iAlive = findMethod("checkAlive"), iGo = findMethod("startGo");
    int iGoVer = findMethod("fishGoAbiVersion");
    int iLease = findMethod("guardLease"), iUse = findMethod("guardUse");
    int iSs = findMethod("ssKey");

    char* cfg = NULL;
    if (iDef >= 0) {
        jstring v = ((jstring(*)(JNIEnv*, jclass))g_methods[iDef].fnPtr)(env, (jclass)0x1);
        if (v) cfg = strdup(((StrObj*)v)->utf8);
    }
    LOGF("[probe] 起点 hostStatus = %.200s\n", statusOnce(env, iStatus));
    if (iInit >= 0) {
        ((void(*)(JNIEnv*, jclass, jobject))g_methods[iInit].fnPtr)(env, (jclass)0x1, (jobject)0x1);
        LOGF("[probe] hostInit 后 = %.200s\n", statusOnce(env, iStatus));
    }
    if (iApply >= 0) {
        jint rc = ((jint(*)(JNIEnv*, jclass, jstring))g_methods[iApply].fnPtr)(env, (jclass)0x1, (jstring)newStr(cfg ? cfg : ""));
        LOGF("[probe] hostApply=%d 后 = %.200s\n", (int)rc, statusOnce(env, iStatus));
    }
    if (iAlive >= 0) {
        ((void(*)(JNIEnv*, jclass))g_methods[iAlive].fnPtr)(env, (jclass)0x1);
        LOGF("[probe] checkAlive 后 = %.200s\n", statusOnce(env, iStatus));
    }
    if (iGoVer >= 0) {
        jint v = ((jint(*)(JNIEnv*, jclass))g_methods[iGoVer].fnPtr)(env, (jclass)0x1);
        LOGF("[probe] fishGoAbiVersion = %d\n", (int)v);
    }
    if (iGo >= 0) {
        BytesObj* empty = (BytesObj*)calloc(1, sizeof(BytesObj));
        empty->magic = MAGIC_BYTES; empty->data = (unsigned char*)calloc(1, 1); empty->len = 0;
        jint rc = ((jint(*)(JNIEnv*, jclass, jint, jstring, jstring, jbyteArray))g_methods[iGo].fnPtr)(
            env, (jclass)0x1, 1, (jstring)newStr(""), (jstring)newStr(""), (jbyteArray)empty);
        LOGF("[probe] startGo(1,\"\",\"\",空)=%d 后 = %.200s\n", (int)rc, statusOnce(env, iStatus));
    }
    if (iSs >= 0 && iLease >= 0 && iUse >= 0) {
        jstring ss = ((jstring(*)(JNIEnv*, jclass))g_methods[iSs].fnPtr)(env, (jclass)0x1);
        char* s = ss ? strdup(((StrObj*)ss)->utf8) : strdup("");
        jlong lease = ((jlong(*)(JNIEnv*, jclass, jint, jstring))g_methods[iLease].fnPtr)(env, (jclass)0x1, 1, (jstring)newStr(s));
        jboolean ok = ((jboolean(*)(JNIEnv*, jclass, jint, jlong, jstring))g_methods[iUse].fnPtr)(env, (jclass)0x1, 1, lease, (jstring)newStr(s));
        LOGF("[probe] guardUse=%d 后 = %.200s\n", (int)ok, statusOnce(env, iStatus));
        free(s);
    }
    free(cfg);
}


/* ── UTF-16 字符串（壳可能用 NewString 拼状态串；缺了它 hostStatus 只会拿到 NULL）── */
static StrObj* newStrW(const jchar* chars, jsize len) {
    StrObj* s = (StrObj*)calloc(1, sizeof(StrObj));
    s->magic = MAGIC_STR;
    s->utf8 = (char*)calloc((size_t)len * 4 + 1, 1);
    jsize n = 0;
    for (jsize i = 0; i < len; i++) {
        unsigned int c = chars[i];
        if (c < 0x80) s->utf8[n++] = (char)c;
        else if (c < 0x800) { s->utf8[n++] = (char)(0xC0 | (c >> 6)); s->utf8[n++] = (char)(0x80 | (c & 0x3F)); }
        else { s->utf8[n++] = (char)(0xE0 | (c >> 12)); s->utf8[n++] = (char)(0x80 | ((c >> 6) & 0x3F)); s->utf8[n++] = (char)(0x80 | (c & 0x3F)); }
    }
    s->utf8[n] = 0;
    s->len = len;
    return s;
}
static jstring impl_NewString(JNIEnv* e, const jchar* chars, jsize len) {
    (void)e;
    if (!chars) return NULL;
    return (jstring)newStrW(chars, len);
}
static const jchar* impl_GetStringChars(JNIEnv* e, jstring js, jboolean* isCopy) {
    (void)e; if (isCopy) *isCopy = JNI_FALSE;
    return js ? (const jchar*)((StrObj*)js)->utf8 : NULL;
}
static void impl_ReleaseStringChars(JNIEnv* e, jstring js, const jchar* c) { (void)e; (void)js; (void)c; }
static void impl_GetStringRegion2(JNIEnv* e, jstring js, jsize start, jsize len, jchar* buf) {
    (void)e;
    if (!js || !buf) return;
    const char* u = ((StrObj*)js)->utf8;
    for (jsize i = 0; i < len; i++) buf[i] = (jchar)(unsigned char)u[start + i];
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
    g_console = fopen("/dev/ttyAMA0", "w");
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
    g_env.IsInstanceOf = impl_IsInstanceOf;   /* 壳用它在 hostInit 后判类型；返回 TRUE 才能往下走 */
    g_env.CallObjectMethod = impl_CallObjectMethodCB;
    g_env.CallObjectMethodV = impl_CallObjectMethodV;
    g_env.CallObjectMethodA = impl_CallObjectMethodA;
    g_env.CallBooleanMethod = impl_CallBooleanMethodCB;
    g_env.CallIntMethod = impl_CallIntMethodCB;
    g_env.CallLongMethod = impl_CallLongMethodCB;
    g_env.CallVoidMethod = impl_CallVoidMethodCB;
    g_env.GetObjectClass = impl_GetObjectClassCB;
    g_env.NewObjectArray = impl_NewObjectArray;
    g_env.GetObjectArrayElement = impl_GetObjectArrayElement;
    g_env.SetObjectArrayElement = impl_SetObjectArrayElement;
    g_env.NewObject = impl_NewObject;
    g_env.PushLocalFrame = impl_PushLocalFrame;
    g_env.PopLocalFrame = impl_PopLocalFrame;
    g_env.NewString = impl_NewString;
    g_env.GetStringChars = impl_GetStringChars;
    g_env.ReleaseStringChars = impl_ReleaseStringChars;
    g_env.GetStringRegion = impl_GetStringRegion2;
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

    /* ★ Android 上 System.load() 会先调 JNI_OnLoad —— 我们之前**从来没调过它**，
       而 so 只导出两个符号：Java_..._register 和 JNI_OnLoad。
       守卫很可能把关键初始化放在 JNI_OnLoad 里（比如 Go 引擎/分派表的准备）。 */
    {
        jint (*onLoad)(JavaVM*, void*) = (jint (*)(JavaVM*, void*))dlsym(h, "JNI_OnLoad");
        if (onLoad) {
            extern struct JNIInvokeInterface g_vmTable;
            /* JavaVM 的布局就是 { functions 指针 }，用本地结构体模拟即可 */
            struct { struct JNIInvokeInterface* functions; } fakeVmS;
            fakeVmS.functions = &g_vmTable;
            jint ver = onLoad((JavaVM*)&fakeVmS, NULL);
            LOGF("[jnihost] JNI_OnLoad 调用 返回 %#x\n", (unsigned)ver);
        } else {
            LOGF("[jnihost] so 里没有 JNI_OnLoad\n");
        }
    }

    void (*reg)(JNIEnv*, jclass) =
        (void (*)(JNIEnv*, jclass))dlsym(h, "Java_com_github_catvod_utils_FishNative_register");
    if (!reg) { LOGF("[jnihost] 缺 register 导出: %s\n", dlerror()); return 3; }

    /* 拿到 so 的加载基址，后面把每个 native 方法换算成文件偏移（给 objdump 反汇编用） */
    Dl_info di; memset(&di, 0, sizeof(di));
    if (dladdr((void*)reg, &di) && di.dli_fbase)
        LOGF("[jnihost] LOADBASE %p\n", di.dli_fbase);

    reg(env, (jclass)0x1);
        LOGF("[jnihost] 注册完成，方法数 = %d\n", g_methodCount);
        /* 把注册到的名字全列出来（合并成一行，串口多行会丢）：
           dex 里 FishNative 有 53 个方法，但壳只注册了 g_methodCount 个。
           少掉的那些（startGo / fishGoAbiVersion / _honHon* 等）如果正是准入
           依赖的，hostAllowed 就永远起不来。 */
        {
            char nameline[4096];
            int pos = snprintf(nameline, sizeof nameline, "[jnihost] 注册名单=");
            for (int i = 0; i < g_methodCount && pos < (int)sizeof(nameline) - 48; i++) {
                pos += snprintf(nameline + pos, sizeof(nameline) - pos, "%s,", g_methods[i].name);
            }
            LOGF("%s\n", nameline);
        }

    /* RE-REGISTER 实验：jar 里声明了 48 个 native，so 首次只注册 44 个
       （未注册：register / startGo / stop / fishGoAbiVersion）。
       如果这几个是"守卫通过后才会补注册"，那么再调一次 register 就会多出来。 */
    if (getenv("JNIHOST_REREG")) {
        int before = g_methodCount;
        reg(env, (jclass)0x1);
        LOGF("[jnihost] 再注册一次：%d -> %d\n", before, g_methodCount);
    }

    int dumpOnly = (argc > 2 && strcmp(argv[2], "--dump") == 0);
    /* 先把手里的方法表打出来 */
    for (int i = 0; i < g_methodCount; i++)
        LOGF("  [%02d] %s %s @ %p\n", i, g_methods[i].name, g_methods[i].signature, g_methods[i].fnPtr);
    LOGF("[jnihost] dump 完成\n");
    if (dumpOnly) return 0;

    int doInit = 0;
    for (int ai = 2; ai < argc; ai++) {
        if (strcmp(argv[ai], "--init") == 0) doInit = 1;
        if (strcmp(argv[ai], "--allow") == 0) g_forceAllow = 1;
        if (strncmp(argv[ai], "--status=", 9) == 0) {
            char* s = hex2str(argv[ai] + 9);
            snprintf(g_statusOverride, sizeof(g_statusOverride), "%s", s);
            free(s);
        }
    }

    /*
     * ★ 必须先 READY 再跑预准入：预准入会触发壳回调 Java（Context.getFilesDir 等），
     *   而回调要等 Java 侧回一行。Java 侧在READY 之前还在等 READY，双方互等会死锁
     *   （实测现象：armlayer 没就绪: CB 0 getFilesDir()...）。
     */
    printf("READY methods=%d\n", g_methodCount);
    fflush(stdout);
    if (doInit) autoInit(env);
    if (getenv("JNIHOST_STATUSPROBE")) statusProbe(env);
    fflush(stdout);

    char line[65536];
    for (;;) {
        char* got = NULL;
        pthread_mutex_lock(&g_ioLock);
        if (g_qHead < g_qTail) { snprintf(line, sizeof(line), "%s", g_queued[g_qHead % 4]); g_qHead++; got = line; }
        pthread_mutex_unlock(&g_ioLock);
        if (!got) { if (!fgets(line, sizeof(line), stdin)) break; }
        if (strncmp(line, "R ", 2) == 0) continue;   /* 迟到的回调应答，忽略 */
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
