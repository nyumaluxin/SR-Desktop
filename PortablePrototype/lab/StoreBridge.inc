// Included in native_accessibility.cpp. Only the private automatic process
// may advance the UIA state. Desktop.StoreOperation owns the mapping.
static jboolean JNICALL storeStep(JNIEnv*, jclass, jint before, jint after, jlong node) {
    wchar_t key[96]{};
    if (GetEnvironmentVariableW(L"SR_STORE_OPERATION", key, 96) != 47 ||
        wcsncmp(key, L"Local\\SR.Store.", 15) != 0) return JNI_FALSE;
    HANDLE file = OpenFileMappingW(FILE_MAP_WRITE, FALSE, key);
    if (!file) return JNI_FALSE;
    auto op = static_cast<volatile LONG*>(MapViewOfFile(file, FILE_MAP_WRITE, 0, 0, 148));
    CloseHandle(file);
    if (!op) return JNI_FALSE;
    bool ok = [&]() {
        if (DWORD(op[0]) != GetCurrentProcessId() || op[1] || op[2] || op[30] != before) return false;
        // Match the selected operation even when a queued callback arrives late.
        wchar_t mode[16]{}, code[16]{};
        if (GetEnvironmentVariableW(L"SR_STORE_UIA", mode, 16) != 1 || mode[0] != L'1') return false;
        DWORD install = GetEnvironmentVariableW(L"SR_DESKTOP_INSTALL", mode, 16);
        DWORD update = GetEnvironmentVariableW(L"SR_STORE_UPDATE_CODE", code, 16);
        if (op[3] == 0) {
            if (install != 1 || mode[0] != L'1' || update) return false;
        } else if (install || op[3] < 0 || !op[6] || !update || update >= 16 ||
                   std::to_wstring(static_cast<LONG>(op[3])) != code) return false;
        if (after < 0) {
            InterlockedExchange(op + 36, static_cast<LONG>(node));
            InterlockedExchange(op + 30, after);
            return true;
        }
        auto window = reinterpret_cast<HWND>(*reinterpret_cast<volatile jlong*>(op + 34));
        DWORD owner = 0;
        if (!window || !GetWindowThreadProcessId(window, &owner) || owner != GetCurrentProcessId()
            || !GetParent(window) || GetWindow(GetParent(window), GW_CHILD) != window) return false;
        if (after != before && (before == 2 || before == 4 || before == 6 || before == 10 || before == 12)) {
            // This is the last permission check before an action. A cancellation
            // which won the race cannot be undone by the queued UIA callback.
            if (*reinterpret_cast<volatile jlong*>(op + 32) != node ||
                InterlockedCompareExchange(op + 31, 1, before) != before) return false;
        } else if (op[31] <= 0) return false;
        // Same-phase reports never touch the target or click permit.
        if (before == after && ((before == 5 && node >= 16 && node <= 31) ||
                                (before == 9 && node >= 1001 && node <= 1100 && node > op[36]) ||
                                (before == 0 && node >= 32 && node <= 40)))
            InterlockedExchange(op + 36, static_cast<LONG>(node));
        if (before != after) {
            if (after == 0 || after == 5 || after == 9) InterlockedExchange(op + 36, 0);
            *reinterpret_cast<volatile jlong*>(op + 32) = node;
            InterlockedExchange(op + 30, after);
        }
        return true;
    }();
    UnmapViewOfFile(const_cast<LONG*>(op));
    return ok ? JNI_TRUE : JNI_FALSE;
}
