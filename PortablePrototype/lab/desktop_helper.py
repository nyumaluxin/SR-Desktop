"""Build the desktop-specific Win.apk UI without modifying the shared native tree."""
import subprocess
from pathlib import Path
from build_winapk_110 import BASE, TOOLS, verified
from permission_ru import localize


def helper(tmp, *, preview=False, pilot=False, store_ui=True, translate_install=False):
    launcher = BASE / "source/windows/launcher"
    original = verified(launcher / "launcher_main.cpp",
                        "7980f6b2204403a27f55dd229d6022227550723a061e83e462e61cf77c8f08d8")
    code = original.read_text("utf8")

    def edit(old, new):
        nonlocal code
        if code.count(old) != 1:
            raise ValueError(old)
        code = code.replace(old, new)

    if store_ui:
        # One desktop operation. The parent owns both kernel objects and publishes
        # its child PID before any store UI is driven. See StoreOperation in Desktop.cs.
        edit("int g_helper_code = -1;", r"""
static HANDLE sr_gate;
static bool sr_bind() {
    wchar_t key[96]{}, profile[4096]{};
    DWORD n=GetEnvironmentVariableW(L"SR_STORE_OPERATION",key,96);
    if (!n) return !GetEnvironmentVariableW(L"WINAPK_SR_STORE",nullptr,0);
    DWORD len=GetEnvironmentVariableW(L"SR_STORE_PROFILE",profile,4096);
    if (n>=96 || !len || len>=4096 || data_dir()!=fs::path(profile)) return false;
    HANDLE map=OpenFileMappingW(FILE_MAP_WRITE,FALSE,key);
    if (!map) return false;
    auto op=static_cast<volatile LONG*>(MapViewOfFile(map,FILE_MAP_WRITE,0,0,128));
    CloseHandle(map);
    if (!op) return false;
    DWORD parent=0;
    HANDLE snap=CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS,0);
    if (snap==INVALID_HANDLE_VALUE) return false;
    PROCESSENTRY32W pe{sizeof(pe)};
    for (BOOL more=Process32FirstW(snap,&pe);more;more=Process32NextW(snap,&pe))
        if (pe.th32ProcessID==GetCurrentProcessId()) {parent=pe.th32ParentProcessID;break;}
    CloseHandle(snap);
    if (!parent || parent!=static_cast<DWORD>(op[0])) return false;
    sr_gate=OpenSemaphoreW(SYNCHRONIZE,FALSE,(std::wstring(key)+L".write").c_str());
    if (!sr_gate || InterlockedCompareExchange(op+1,GetCurrentProcessId(),0)!=0) return false;
    sr_op=op;
    return true;
}
static void sr_report(int code) {
    if (sr_op) InterlockedExchange(sr_op+2,code==0?2:code==3?3:code==6?4:5);
}
int g_helper_code = -1;""")
        edit("        const int code = helper_main(argc, argv);", """
        if (!sr_bind()) return 5;
        const int code = helper_main(argc, argv);
        sr_report(code);""")
        edit("    g_helper_code = code;", "    g_helper_code = code;\n    sr_report(code);")
        edit('    if (verb == L"uninstall") {', """
    if (sr_op && verb != L"install") return helper_fail(6,"policy","unexpected operation");
    if (verb == L"uninstall") {""")
        # Certificate SHA-256 from verified RuStore 2.20.0 (2000077), update-test-1712a.
        edit('    bool other_signer = false;', """
    if (sr_op) {
        const auto v=fact(facts,"VERSIONCODE");
        const auto name=fact(facts,"VERSIONNAME");
        const auto id=std::atoll(v.c_str());
        if (requestor!=L"ru.vk.store" || pkg!="ru.yandex.smartreserve" || !verified ||
            fact(facts,"SIGNER")!="aca405ded8b25cb2e8c6da69425d2b4307d087c1276fc06ad5942731ccc51dba" ||
            id<=0 || id>2147483647 || v!=std::to_string(id) || name.empty() || name.size()>27 ||
            name.find_first_not_of("0123456789.")!=std::string::npos ||
            (sr_op[3] && (!update || id!=sr_op[3] || name!=wide_to_utf8(reinterpret_cast<const wchar_t*>(const_cast<LONG*>(sr_op+6))))))
            return helper_fail(6,"policy","unexpected source, package, signer or version");
        sr_op[4]=static_cast<LONG>(id);
        for (size_t i=0;i<=name.size();++i)
            reinterpret_cast<volatile wchar_t*>(sr_op+16)[i]=name[i];
    }
    bool other_signer = false;""")
        if pilot:
            # A discovery job owns no write permit. Publish only verified metadata,
            # and reject the transaction before consent or package replacement.
            edit('static HANDLE sr_gate;', 'static HANDLE sr_gate;\nstatic LONG sr_discovery=0;')
            edit('code==0?2:code==3?3:code==6?4:5', 'sr_discovery?sr_discovery:code==0?2:code==3?3:code==6?4:5')
            edit('name.find_first_not_of("0123456789.")!=std::string::npos ||', '''
            name.find_first_not_of("0123456789.")!=std::string::npos)
            return helper_fail(6,"policy","unexpected source, package, signer or version");
        if (GetEnvironmentVariableW(L"SR_STORE_DISCOVER",nullptr,0)) {
            if (update && sr_op[3]>0) {
                sr_op[4]=static_cast<LONG>(id);
                for (size_t i=0;i<=name.size();++i)
                    reinterpret_cast<volatile wchar_t*>(sr_op+16)[i]=name[i];
                sr_discovery=id>sr_op[3]?6:7;
            }
            return helper_fail(6,"policy","inspection only");
        }
        if (''')
        edit('        if (now_code > 0 && have_code > 0 && now_code < have_code) {', """
        if (sr_op && (!known || other_signer || fact(have,"VERIFIED")!="1" ||
                      fact(have,"PACKAGE")!=pkg || have_code<=0 || now_code<have_code ||
                      (sr_op[3] && now_code==have_code)))
            return helper_fail(6,"policy","incompatible installed package");
        if (now_code > 0 && have_code > 0 && now_code < have_code) {""")
        edit("    const bool agreed =", """
    // Never grant store-wide consent. Only replace the ordinary question.
    bool automatic=sr_op && sr_op[5]==1 && !store && !system_store &&
        winapk::launcher::sensitive_permissions(asks).empty();
    const bool agreed = automatic ||""")
        edit("    helper_progress(0.1, \"consented\");", """
    if (sr_op) {
        if (WaitForSingleObject(sr_gate,0)!=WAIT_OBJECT_0) return helper_fail(3,"cancelled","cancelled");
        InterlockedExchange(sr_op+2,1);
    }
    helper_progress(0.1, "consented");""")
        edit("    g_helper_pkg = pkg;", """    g_helper_pkg = pkg;
    if (sr_op) g_helper_installer = "ru.vk.store";""")
        edit("HWND open_tool_window(const wchar_t* cls,", "static volatile LONG* sr_op;\nHWND open_tool_window(const wchar_t* cls,")
        edit("HWND hwnd = CreateWindowExW(layout_style(), cls, title, style, x, y, w, h, over_library ? g_main : nullptr,",
             """const bool staged = sr_op && sr_op[5]==1 && !wcscmp(cls, L"WinApkInstall");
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
    if translate_install:
        edit("        const int code = helper_main(argc, argv);",
             "        sr_permission_ui = true;\n        const int code = helper_main(argc, argv);")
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

def store_window(tmp, host):
    """Keep the embedded store at the density used by the verified screen regions."""
    path = verified(host/"win32_window.cpp",
                    "c8e590438702e653576393eabdad88e44b04dd66649034a8487701a2b295ad10")
    code = path.read_text("utf8")
    code = code.replace("float keep_scale(UINT dpi) {", """
bool sr_store_surface = false;
float keep_scale(UINT dpi) {
    if (sr_store_surface) return 1.0f;""")
    code = code.replace("    g_plan.scale = parent ? natural", """
    sr_store_surface = parent && GetEnvironmentVariableW(L"WINAPK_SR_STORE", nullptr, 0) > 0;
    g_plan.scale = parent ? (sr_store_surface ? 1.0f : natural)""")
    src = tmp/"win32_window.cpp"
    src.write_text(code, "utf8")
    return src


def shared_runtime(tmp, host, *, desktop_api=False):
    """Lab build only. Read the install helper's output without running AppInstall again."""
    code = verified(host/"runtime_main.cpp",
                    "4f6bd41a4af625e7bb53ad966ce74597455cce4ec44365a3b912076bd1042ee5").read_text("utf8")

    def edit(old, new):
        nonlocal code
        if code.count(old) != 1:
            raise ValueError("Unexpected shared runtime source: " + old)
        code = code.replace(old, new)

    if desktop_api:
        # AppInstall runs before DEX conversion in a separate tool JVM.
        edit('        const int rc = run_java(*o, o->lib / "winapk-tools.jar", L"com.winapk.tools.AppInstall",\n'
             '                                {o->apk.wstring(), android_root.wstring(), abis, record.wstring()});',
             '''        std::vector<std::wstring> tool_opts;
        if (o->install_only && o->apk.filename() == L"ru.yandex.smartreserve.apk")
            tool_opts = {L"-Xms32m", L"-XX:+UseSerialGC"};
        const int rc = run_java(*o, o->lib / "winapk-tools.jar", L"com.winapk.tools.AppInstall",
                                {o->apk.wstring(), android_root.wstring(), abis, record.wstring()}, 0, tool_opts);''')
        # The token service inherits the foreground process environment. It has
        # no app UI and must not write into the app's framework archive folder.
        edit("    if (b.options.gms || b.options.verify || b.options.app_links || b.options.java_test) {", """
    if (b.options.gms && b.options.gms_args.size() == 1 && b.options.gms_args[0] == L"token-service") {
        SetEnvironmentVariableW(L"WINAPK_CDS_DIR", nullptr);
        SetEnvironmentVariableW(L"MACAPK_JVM_OPTS", L"-Xms8m -XX:MinHeapFreeRatio=20 -XX:MaxHeapFreeRatio=40");
    }
    if (b.options.gms || b.options.verify || b.options.app_links || b.options.java_test) {""")
        # Keep Win.apk's JIT selection, heap cap and OOM retry for both attempts.
        edit("    const std::vector<std::wstring> jit = dex_jit_options(o.apk);", """
    auto jit = dex_jit_options(o.apk);
    if (o.install_only && app_dir.filename() == L"ru.yandex.smartreserve") {
        jit.push_back(L"-Xms32m");
        jit.push_back(L"-XX:+UseSerialGC");
    }""")
    edit("    bool install_only = false;", "    bool shared_code = false;\n    bool install_only = false;")
    edit('        else if (a == L"--install-only") o->install_only = true;', '''
        else if (a == L"--sr-shared-code") o->shared_code = true;
        else if (a == L"--install-only") o->install_only = true;''')
    edit("    if (!why) return true;", """    if (!why) return true;
    // Consumers may never replace a shared JAR or use the fallback converter.
    if (o.shared_code) return false;""")
    edit('    if (!install_app(&b.options, b.options.data / "android")) return 1;', '''
    fs::path code_dir = b.app_dir;
    if (b.options.shared_code) {
        const auto library = b.options.apk.parent_path();
        if (b.options.install_only || !library.is_absolute() || library.filename() != L"library" ||
            b.options.apk.filename() != L"ru.yandex.smartreserve.apk") return 21;
        const auto store = library.parent_path();
        // AppInstall.java in this pinned revision uses fixed nonces. Never follow
        // a profile's .installed path. Only accept the store's hard-linked base.
        const auto dir = store / "android/data/app/~~m4c4pk0Zx9AbC1dEfGhIjw==" /
                         "ru.yandex.smartreserve-Qm4c4pk0Zx9AbC1dEfGh8Q==";
        const auto base = dir / "base.apk";
        if (!fs::equivalent(base, b.options.apk, ec) || ec ||
            !fs::is_directory(dir / "lib/x86_64", ec) || ec) return 22;
        b.options.apk = base;
        code_dir = store / "apps/ru.yandex.smartreserve";
    } else if (!install_app(&b.options, b.options.data / "android")) return 1;''')
    edit("    prepare_arm64(b.options, b.app_dir);\n    if (!convert_dex(b.options, b.app_dir, &b.app_jar)) return 1;",
         """    if (!b.options.shared_code) prepare_arm64(b.options, b.app_dir);
    if (!convert_dex(b.options, code_dir, &b.app_jar)) return b.options.shared_code ? 23 : 1;""")
    src = tmp/"runtime_main.cpp"
    src.write_text(code, "utf8")
    return src


def session_sources(tmp, host):
    engine = verified(host/"webview2_host.cpp",
                      "9e649f158c07b5726a92d998e5d1388f15b604599e5fe335ba221bd197170fd6").read_text("utf8")
    view = verified(host/"native_webview.cpp",
                    "25690ba6ef24bb3cd9b71906c5bebd039a7f8136b838f317798fb62c02411911").read_text("utf8")
    # COM objects and creation callbacks belong to their own STA. Both use
    # the runtime's existing per-profile folder and WebView2 loader.
    start = engine.index("EnvState g_env_state")
    end = engine.index("\n\nvoid env_settle", start)
    state = engine[start:end].splitlines()
    if len(state) != 5:
        raise ValueError("Unexpected WebView2 environment state")
    engine = engine[:start] + "\n".join("thread_local " + line for line in state) + engine[end:]
    marker = "// ---- cookies "
    start = view.index(marker)
    head, body = view[:start], view[start:]
    split = body.index("void JNICALL Wv_nativeCookieSet")
    body = (body[:split].replace("wv2::post([shared, fn]", "session_post([shared, fn]") +
            body[split:].replace("wv2::post(", "session_post("))
    body = body.replace("    for (auto& [id, v] : g_views) {",
                        "    if (!separate_session_thread()) for (auto& [id, v] : g_views) {", 1)
    # The hidden parent needs no view window procedure or cross-thread view map.
    body = body.replace("    register_host_class();\n    g_cookie_parent = CreateWindowExW(WS_EX_TOOLWINDOW, kHostClass,",
                        '    g_cookie_parent = CreateWindowExW(WS_EX_TOOLWINDOW, L"STATIC",')
    if body.count("session_post(") != 3 or "register_host_class();" in body:
        raise ValueError("Unexpected WebView2 cookie bridge")
    worker = Path(__file__).with_name("WebSession.inc").read_text("utf8")
    engine_src, view_src = tmp/"webview2_host.cpp", tmp/"native_webview.cpp"
    engine_src.write_text(engine, "utf8")
    view_src.write_text(head + marker + "Desktop\n" + worker + "\n" + body, "utf8")
    return engine_src, view_src


def audio_runtime(tmp, *, shared=False, store_ui=True, desktop_api=False):
    """Relink the prepared runtime with per-instance gain, leaving RuStore at unity."""
    import hashlib
    host = BASE / "source/windows/host"
    native = BASE / "native"
    edge = (native/"build.ninja").read_text("utf8").split("build winapk-runtime.exe: ")[1].splitlines()
    objects = edge[0].split(" | ")[0].split()[1:]
    libraries = edge[3].split("LINK_LIBRARIES = ")[1].split()
    audio = "CMakeFiles/winapk-runtime.dir/host/audio_engine.cpp.obj"
    # Only accept the exact local link inputs for the pinned Windows runtime.
    inputs = [host/"audio_engine.cpp", host/"audio_engine.h"]
    flags = []
    for arg in objects + libraries:
        if arg.startswith("-l"):
            flags.append(arg)
        elif arg != audio:
            inputs.append(native/arg if not arg.endswith("/libz.a") else TOOLS/"zlib-1.4/libz.a")
    digest = hashlib.sha256(" ".join(flags).encode())
    for path in inputs:
        digest.update(hashlib.sha256(path.read_bytes()).digest())
    if digest.hexdigest() != "45e3ef07834ceaac73f858eb982888a06b64b01fc6a714068dbd2afccd17cbd9":
        raise ValueError("Unexpected audio link inputs "+digest.hexdigest())
    code = inputs[0].read_text("utf8")
    if code.count("        std::vector<float> mixbuf;\n        while (!default_changed_") != 1:
        raise ValueError("Unexpected audio render loop")
    code = code.replace("        std::vector<float> mixbuf;\n        while (!default_changed_", r"""
        wchar_t key[80]{};
        DWORD length = GetEnvironmentVariableW(L"WINAPK_SR_VOLUME", key, 80);
        HANDLE level = length && length < 80 ? OpenFileMappingW(FILE_MAP_READ, FALSE, key) : nullptr;
        auto percent = level ? static_cast<const volatile LONG*>(MapViewOfFile(level, FILE_MAP_READ, 0, 0, 4)) : nullptr;
        if (level) CloseHandle(level);
        std::vector<float> mixbuf;
        while (!default_changed_""")
    code = code.replace("            mix(mixbuf.data(), frames);", """
            mix(mixbuf.data(), frames);
            const int value = percent ? *percent : 100;
            const float gain = std::clamp(value, 0, 100) / 100.0f;
            if (gain != 1.0f) for (float& sample : mixbuf) sample *= gain;""", 1)
    code = code.replace("        client->Stop();", """
        if (percent) UnmapViewOfFile(const_cast<const LONG*>(percent));
        client->Stop();""")
    src = tmp/"audio_engine.cpp"
    src.write_text(code, "utf8")
    if store_ui:
        window = native/"CMakeFiles/winapk-runtime.dir/host/win32_window.cpp.obj"
        inputs[inputs.index(window)] = store_window(tmp, host)
        access = verified(host/"native_accessibility.cpp",
                          "a2b0adce7d5e1fe7dc1063a6f5862bca5ec360220981d72b9509430d596325ca").read_text("utf8")
        marker = "const HostMethod kMethods[] = {"
        if access.count(marker) != 1:
            raise ValueError("Unexpected accessibility entry points")
        bridge = Path(__file__).with_name("StoreBridge.inc").read_text("utf8")
        access = access.replace(marker, bridge + "\n" + marker + """
    WINAPK_HOST_NATIVE(kCls, "storeStep", "(IIJ)Z", storeStep),""")
        acc = tmp/"native_accessibility.cpp"
        acc.write_text('#include <windows.h>\n' + access, "utf8")
        inputs[inputs.index(native/"CMakeFiles/winapk-runtime.dir/host/native_accessibility.cpp.obj")] = acc
    if shared:
        inputs[inputs.index(native/"CMakeFiles/winapk-runtime.dir/host/runtime_main.cpp.obj")] = shared_runtime(
            tmp, host, desktop_api=desktop_api)
    if desktop_api:
        for unit in session_sources(tmp, host):
            inputs[inputs.index(native/"CMakeFiles/winapk-runtime.dir/host"/(unit.name+".obj"))] = unit
    jni = TOOLS/"jdk/jdk-21.0.13.1+2/include"
    target = tmp/"winapk-runtime.exe"
    cxx = TOOLS/"llvm/llvm-mingw-20261215-ucrt-x86_64/bin/clang++.exe"
    subprocess.run([cxx, "-DNOMINMAX", "-DWIN32_LEAN_AND_MEAN", "-D_WIN32_WINNT=0x0A00",
                    "-DWINVER=0x0A00", "-O3", "-DNDEBUG", "-std=gnu++17", "-static", "-municode",
                    "-I", jni, "-I", jni/"win32", "-I", host, "-I", host.parent/"include", "-I", host.parent/"compat",
                    "-I", BASE/"source/thirdparty/webview2-sdk/include", src, *inputs[2:], *flags, "-o", target], check=True, timeout=180)
    return target
