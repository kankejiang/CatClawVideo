#include <jni.h>
#include <cstdlib>
#include <cstring>

namespace node {
int Start(int argc, char *argv[]);
}

extern "C" JNIEXPORT jint JNICALL
Java_com_catclaw_video_data_provider_NodeBridge_start(
        JNIEnv *env, jclass, jobjectArray arguments) {
    if (arguments == nullptr) return -1;
    const jsize count = env->GetArrayLength(arguments);
    if (count <= 0) return -1;
    size_t bufferSize = 0;
    for (jsize i = 0; i < count; ++i) {
        auto value = static_cast<jstring>(env->GetObjectArrayElement(arguments, i));
        if (value == nullptr) return -1;
        bufferSize += static_cast<size_t>(env->GetStringUTFLength(value)) + 1;
        env->DeleteLocalRef(value);
    }
    char *buffer = static_cast<char *>(calloc(bufferSize, 1));
    char **argv = static_cast<char **>(
            calloc(static_cast<size_t>(count) + 1, sizeof(char *)));
    if (buffer == nullptr || argv == nullptr) {
        free(buffer);
        free(argv);
        return -1;
    }
    char *position = buffer;
    for (jsize i = 0; i < count; ++i) {
        auto value = static_cast<jstring>(env->GetObjectArrayElement(arguments, i));
        if (value == nullptr) break;
        const char *utf = env->GetStringUTFChars(value, nullptr);
        if (utf == nullptr) break;
        const size_t length = strlen(utf);
        memcpy(position, utf, length);
        argv[i] = position;
        position += length + 1;
        env->ReleaseStringUTFChars(value, utf);
        env->DeleteLocalRef(value);
    }
    const int result = node::Start(count, argv);
    free(argv);
    free(buffer);
    return result;
}
