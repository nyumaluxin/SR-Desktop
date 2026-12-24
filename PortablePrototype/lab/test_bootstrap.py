"""Native tests. --download verifies signed files without starting installers."""
import subprocess
import sys
import tempfile
from pathlib import Path
from build_winapk_110 import BASE, LAB, TOOLS

source=r"""
#define SR_BOOT_TEST
#include "Bootstrap.cpp"
#include <cassert>
#include <thread>
// Compiled in place of the real installer. No system changes or network.
bool waitForCancel=false;
Result install(const LockedFolder&,const Component&,Transfer& tx) {
    tx.deadline=steady_clock::now()+seconds(5);
    if(waitForCancel) {
        while(!tx.cancel) { tx.check(); std::this_thread::sleep_for(milliseconds(10)); }
        tx.check();
    }
    tx.phase=2;
    std::this_thread::sleep_for(milliseconds(450));
    return Result::ready;
}
int button=0;
BOOL CALLBACK click(HWND w,LPARAM) {
    wchar_t caption[60]={};
    GetWindowTextW(w,caption,60);
    if(wcscmp(caption,title)==0) PostMessageW(w,TDM_CLICK_BUTTON,button,0);
    return TRUE;
}
void CALLBACK tick(HWND,UINT,UINT_PTR,DWORD) {EnumThreadWindows(GetCurrentThreadId(),click,0);}
void dialogs() {
    LockedFolder root(L"fixtures");
    auto timer=SetTimer(nullptr,0,150,tick);
    button=IDCANCEL;
    assert(!consent(Plan{&net,&web}));
    button=100;
    assert(consent(Plan{&web}));
    button=IDCANCEL;
    waitForCancel=true;
    bool cancelled=false;
    try {Progress(web,root).run();} catch(const Error& e){cancelled=e.text==L"Загрузка отменена.";}
    assert(cancelled);
    KillTimer(nullptr,timer);
    waitForCancel=false;
    assert(Progress(net,root).run()==Result::ready);
    printf("Consent, decline, cancellation and completion passed\n");
}
int main(int argc,char** argv) {
    try {
        auto yes=State::ready,no=State::absent;
        assert(plan(yes,yes).empty() && plan(no,yes)==Plan{&net} && plan(yes,no)==Plan{&web});
        assert(plan(no,no)==Plan({&net,&web}));
        bool refused=false;
        try {plan(State::unknown,no);} catch(const Error&){refused=true;}
        assert(refused && version(ERROR_ACCESS_DENIED,false)==State::unknown);
        assert(outcome(0,yes)==Result::ready && outcome(3010,no)==Result::reboot && outcome(1641,no)==Result::reboot);
        for(auto code:{0,1602,1603,1223}) {
            refused=false;
            try {outcome(code,no);} catch(const Error&){refused=true;}
            assert(refused);
        }
        assert(!allowed(L"download.microsoft.com.example.org") && !allowed(L"localhost"));
        wchar_t exe[MAX_PATH];
        assert(GetModuleFileNameW(nullptr,exe,MAX_PATH));
        auto locked=openLocked(exe);
        assert(!trusted(exe,locked.get(),net));
        printf("Native checks passed. Framework=%d, WebView2=%d (1=ready)\n",(int)detect(net),(int)detect(web));
        if(argc==2 && !strcmp(argv[1],"--dialogs")) dialogs();
        if(argc==2 && !strcmp(argv[1],"--download")) {
            LockedFolder root(L"fixtures");
            for(auto c:{&net,&web}) {
                Installer file(root,*c);
                Transfer tx;
                auto handle=file.fetch(*c,tx);
                assert(!trusted(file.path,handle.get(),c==&net?web:net));
                printf("Signed download verified, wrong product refused: %ls\n",c->filename);
            }
        }
        return 0;
    } catch(const Error& e) {
        fwprintf(stderr,L"%ls (code %lu)\n",e.text.c_str(),GetLastError());
        return 1;
    }
}
"""
with tempfile.TemporaryDirectory(dir=BASE,prefix="Загрузка тест ") as folder:
    work=Path(folder)
    cpp=work/"probe.cpp"
    cpp.write_text(source,"utf8")
    exe=work/"probe.exe"
    cxx=TOOLS/"llvm/llvm-mingw-20261215-ucrt-x86_64/bin/clang++.exe"
    (work/"test.manifest").write_text("""<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
    <dependency><dependentAssembly><assemblyIdentity type="win32" name="Microsoft.Windows.Common-Controls"
    version="6.0.0.0" processorArchitecture="amd64" publicKeyToken="6595b64144ccf1df" language="*"/>
    </dependentAssembly></dependency></assembly>""","ascii")
    (work/"test.rc").write_text('1 24 "test.manifest"\n',"ascii")
    subprocess.run([cxx.with_name("windres.exe"),"test.rc","test.obj"],cwd=work,check=True,timeout=45)
    subprocess.run([cxx,"test.obj","-DUNICODE","-D_UNICODE","-std=c++17","-static","-I",LAB,cpp,"-o",exe,
                    "-lcomctl32","-lshell32","-lole32","-lwintrust","-lwinhttp","-lcrypt32","-lversion","-luuid"],
                   cwd=work,check=True,timeout=60)
    subprocess.run([exe,*sys.argv[1:]],cwd=work,timeout=420,check=True)
    if (work/"fixtures").exists():
        assert not list((work/"fixtures").iterdir())
