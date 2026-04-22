#include "mirrly_native.h"

const char*
mirrly_get_version(void) {
#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    return "mirrly-native-stage7-hardening";
#else
    return "mirrly-native-stage7-hardening-scaffold";
#endif
}
