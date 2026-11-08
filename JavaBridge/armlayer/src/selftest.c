#include <stdio.h>
#include <dlfcn.h>
#include <string.h>

int main(int argc, char** argv) {
    printf("ARMLAYER_SELFTEST_OK argc=%d\n", argc);
    if (argc > 1) {
        printf("dlopen(%s) ...\n", argv[1]);
        void* h = dlopen(argv[1], RTLD_NOW);
        if (!h) { printf("dlopen FAILED: %s\n", dlerror()); return 2; }
        printf("dlopen OK handle=%p\n", h);
        void* sym = dlsym(h, "Java_com_github_catvod_utils_FishNative_register");
        printf("dlsym(register) = %p\n", sym);
    }
    return 0;
}
