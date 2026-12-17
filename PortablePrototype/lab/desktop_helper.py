"""Build the desktop-specific Win.apk UI without modifying the shared native tree."""
import subprocess
from build_winapk_110 import BASE, TOOLS, verified
from permission_ru import localize


def helper(tmp, *, preview=False):
    launcher = BASE / "source/windows/launcher"
    original = verified(launcher / "launcher_main.cpp",
                        "7980f6b2204403a27f55dd229d6022227550723a061e83e462e61cf77c8f08d8")
    code = original.read_text("utf8")

    def edit(old, new):
        nonlocal code
        if code.count(old) != 1:
            raise ValueError(old)
        code = code.replace(old, new)

    # Only the exact first-install dialog and its progress window are staged.
    # The existing dialog, default Cancel, signature checks and decision are unchanged.
    edit("    const DWORD ex = layout_style() | (p.owner ? 0 : WS_EX_TOPMOST);", """
    const bool staged = !p.owner && p.app == L"ru.yandex.smartreserve" &&
        p.note == L"ru.vk.store asks to install it." &&
        p.question == L"Do you want to install this app?" &&
        GetEnvironmentVariableW(L"SR_DESKTOP_INSTALL", nullptr, 0) > 0;
    const DWORD ex = layout_style() | (staged ? WS_EX_TOOLWINDOW : (p.owner ? 0 : WS_EX_TOPMOST));""")
    edit("style, x, y, fw, fh, p.owner,", """style,
        staged ? GetSystemMetrics(SM_XVIRTUALSCREEN)-fw-10 : x,
        staged ? GetSystemMetrics(SM_YVIRTUALSCREEN)-fh-10 : y, fw, fh, p.owner,""")
    edit("    ShowWindow(p.window, SW_SHOW);\n    SetForegroundWindow(p.window);",
         """    ShowWindow(p.window, staged ? SW_SHOWNOACTIVATE : SW_SHOW);
    if (!staged) SetForegroundWindow(p.window);""")
    edit("HWND open_tool_window(const wchar_t* cls,", """static bool sr_install_progress = false;
HWND open_tool_window(const wchar_t* cls,""")
    edit("    g_helper_pkg = pkg;", """    g_helper_pkg = pkg;
    sr_install_progress = !update && pkg == "ru.yandex.smartreserve" &&
        GetEnvironmentVariableW(L"SR_DESKTOP_INSTALL", nullptr, 0) > 0;""")
    edit("HWND hwnd = CreateWindowExW(layout_style(), cls, title, style, x, y, w, h, over_library ? g_main : nullptr,",
         """const bool staged = sr_install_progress && !wcscmp(cls, L"WinApkInstall");
    HWND hwnd = CreateWindowExW(layout_style() | (staged ? WS_EX_TOOLWINDOW : 0), cls, title, style,
        staged ? GetSystemMetrics(SM_XVIRTUALSCREEN)-w-10 : x,
        staged ? GetSystemMetrics(SM_YVIRTUALSCREEN)-h-10 : y, w, h, over_library ? g_main : nullptr,""")
    edit("        theme_window(hwnd);\n        ShowWindow(hwnd, SW_SHOW);\n        SetForegroundWindow(hwnd);",
         """        theme_window(hwnd);
        ShowWindow(hwnd, staged ? SW_SHOWNOACTIVATE : SW_SHOW);
        if (!staged) SetForegroundWindow(hwnd);""")
    # Route this one question to the first-run form. Keep resolve(), permission
    # group validation and the normal signed record() path in the helper.
    edit("    int answer = ask(c, question(c.id, prompt, perms, level), note ? tr(note) : L\"\",", """
    int answer = 0;
    const std::string notify = "android.permission.POST_NOTIFICATIONS";
    if (prompt == "notifications" && c.id.package == "ru.yandex.smartreserve" &&
        perms.size() == 1 && perms.front() == notify && !cur.count(notify) && partial.empty() &&
        std::all_of(members.begin(), members.end(), [&](const std::string& m){return m == notify;})) {
        wchar_t buf[32]{};
        DWORD length = GetEnvironmentVariableW(L"SR_DESKTOP_WINDOW", buf, 32);
        HWND form = length && length < 32 ? reinterpret_cast<HWND>(
            static_cast<uintptr_t>(wcstoull(buf,nullptr,10))) : nullptr;
        DWORD owner=0;
        if (form && GetWindowThreadProcessId(form,&owner) && owner) {
            DWORD parent=0;
            HANDLE snap=CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS,0);
            if (snap!=INVALID_HANDLE_VALUE) {
                PROCESSENTRY32W pe{sizeof(pe)};
                for (BOOL more=Process32FirstW(snap,&pe);more;more=Process32NextW(snap,&pe)) {
                    if (pe.th32ProcessID==c.pid) {parent=pe.th32ParentProcessID; break;}
                }
                CloseHandle(snap);
            }
            DWORD_PTR response=0;
            if (parent==owner && SendMessageTimeoutW(form,WM_APP+0x210,c.pid,GetCurrentProcessId(),
                    SMTO_ABORTIFHUNG|SMTO_BLOCK,2500,&response)) {
                if (response==1) answer=kAnswerAllow;
                if (response==2) answer=kAnswerDeny;
            }
        }
    }
    if (!answer) answer = ask(c, question(c.id, prompt, perms, level), note ? tr(note) : L"",""")
    # Preserve upstream data paths, identifiers and legal notices.
    code = code.replace('p.caption = L"Win.apk";', 'p.caption = L"SR Desktop";')
    edit('draw_text(g, L"Win.apk",', 'draw_text(g, L"SR Desktop",')
    edit('wc.lpszClassName, L"Win.apk",', 'wc.lpszClassName, L"SR Desktop",')
    edit('job_title(*hero) : std::wstring(L"Win.apk")', 'job_title(*hero) : std::wstring(L"SR Desktop")')
    code = localize(code)
    if preview:
        # Separate UI test binary. No permission handler or app profile is invoked.
        edit("        const int code = permission_main(argc, argv);", """
        Prompt sample;
        sample.app = L"SR Desktop";
        appops::Identity id{};
        id.label = "SR Desktop";
        sample.question = appops::question(id, "nearby_devices", {}, 33);
        sample.note = tr(L"These are the Bluetooth devices near this PC.");
        sample.buttons = {{IDOK,tr(L"Allow")},{IDCANCEL,tr(L"Don't allow")}};
        sample.default_id = IDCANCEL;
        const int code = run_prompt(sample, GetCurrentProcessId()) == IDOK ? 1 : 0;""")
    src = tmp / "launcher_main.cpp"
    src.write_text(code, "utf8")
    rc = BASE / "native/CMakeFiles/winapk-launcher.dir/launcher/launcher.rc.obj"
    cxx = TOOLS / "llvm/llvm-mingw-20261215-ucrt-x86_64/bin/clang++.exe"
    target = tmp / "Win.apk.exe"
    libs = "comctl32 shell32 ole32 uuid gdiplus dwmapi uxtheme gdi32 winhttp bcrypt crypt32 wintrust version kernel32 user32 gdi32 winspool shell32 ole32 oleaut32 uuid comdlg32 advapi32"
    subprocess.run([cxx,"-DUNICODE","-D_UNICODE","-DWINVER=0x0A00","-D_WIN32_WINNT=0x0A00",
                    "-I",launcher,"-I",BASE/"native/launcher","-O3","-DNDEBUG","-std=gnu++17",
                    "-mwindows","-municode","-static",src,rc,"-o",target,
                    *["-l"+lib for lib in libs.split()]],check=True,timeout=240)
    return target
