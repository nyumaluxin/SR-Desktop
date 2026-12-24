// Native entry point. No CLR imports, even when the Framework is missing.
#define NOMINMAX
#define _WIN32_WINNT 0x0A00
#include <windows.h>
#include <commctrl.h>
#include <versionhelpers.h>
#include <shlobj.h>
#include <winhttp.h>
#include <wintrust.h>
#include <softpub.h>
#include <initguid.h>
#include <mscoree.h>
#include <atomic>
#include <future>
#include <string>
#include <vector>
#include <memory>
#include <algorithm>
#include <chrono>
#include <cstdio>

using std::wstring;
using namespace std::chrono;
struct FileCloser { void operator()(HANDLE h) const { if(h!=INVALID_HANDLE_VALUE) CloseHandle(h); } };
using File=std::unique_ptr<void,FileCloser>;
using Http=std::unique_ptr<void,decltype(&WinHttpCloseHandle)>;
constexpr auto title=L"SR Desktop";
struct Error { wstring text; };
void require(bool ok, const wchar_t* message) {
    if(!ok) throw Error{message};
}
enum class State { absent,ready,unknown };
struct Component {
    const wchar_t *name,*url,*filename,*original,*arguments;
    bool elevate;
};
const Component net={L"Microsoft .NET Framework 4.8",L"https://go.microsoft.com/fwlink/?LinkId=2085155",
    L"ndp48-web.exe",L"NDP48-Web.exe",L"/passive /norestart /showfinalerror",true};
const Component web={L"Microsoft Edge WebView2 Runtime",L"https://go.microsoft.com/fwlink/p/?LinkId=2124703",
    L"MicrosoftEdgeWebview2Setup.exe",L"MicrosoftEdgeUpdateSetup.exe",L"/silent /install",false};
State version(LSTATUS rc,bool present) {
    if(rc==ERROR_SUCCESS) return present?State::ready:State::absent;
    if(rc==ERROR_FILE_NOT_FOUND || rc==ERROR_PATH_NOT_FOUND) return State::absent;
    return State::unknown;
}
State webVersion(HKEY hive) {
    wchar_t pv[80]={};
    DWORD bytes=sizeof pv;
    auto rc=RegGetValueW(hive,L"SOFTWARE\\Microsoft\\EdgeUpdate\\Clients\\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}",
        L"pv",RRF_RT_REG_SZ|RRF_SUBKEY_WOW6432KEY,nullptr,pv,&bytes);
    if(rc!=ERROR_SUCCESS || !pv[0]) return version(rc,false);
    unsigned a,b,c,d;
    wchar_t tail;
    if(wcslen(pv)>39 || wcsspn(pv,L"0123456789.")!=wcslen(pv) ||
        swscanf(pv,L"%9u.%9u.%9u.%9u%lc",&a,&b,&c,&d,&tail)!=4) return State::unknown;
    return version(rc,a||b||c||d);
}
State detect(const Component& c) {
    if(c.elevate) {
        DWORD release=0,bytes=sizeof release;
        auto rc=RegGetValueW(HKEY_LOCAL_MACHINE,L"SOFTWARE\\Microsoft\\NET Framework Setup\\NDP\\v4\\Full",
            L"Release",RRF_RT_REG_DWORD|RRF_SUBKEY_WOW6464KEY,nullptr,&release,&bytes);
        return version(rc,release>=528040);
    }
    auto machine=webVersion(HKEY_LOCAL_MACHINE),user=webVersion(HKEY_CURRENT_USER);
    if(machine==State::ready || user==State::ready) return State::ready;
    return machine==State::unknown || user==State::unknown?State::unknown:State::absent;
}
using Plan=std::vector<const Component*>;
Plan plan(State framework,State browser) {
    Plan result;
    for(auto p:{&net,&web}) {
        State status=p==&net?framework:browser;
        if(status==State::unknown) throw Error{wstring(L"Не удалось проверить ")+p->name+
            L". Проверьте доступ к реестру Windows или обратитесь к администратору."};
        if(status==State::absent) result.push_back(p);
    }
    return result;
}

bool trusted(const wstring& path,HANDLE locked,const Component& c) {
    WINTRUST_FILE_INFO file={sizeof file};
    file.pcwszFilePath=path.c_str(); file.hFile=locked;
    WINTRUST_DATA data={sizeof data};
    data.dwUIChoice=WTD_UI_NONE; data.fdwRevocationChecks=WTD_REVOKE_WHOLECHAIN;
    data.dwUnionChoice=WTD_CHOICE_FILE; data.pFile=&file;
    data.dwStateAction=WTD_STATEACTION_VERIFY;
    data.dwProvFlags=WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT;
    GUID action=WINTRUST_ACTION_GENERIC_VERIFY_V2;
    bool valid=false;
    if(WinVerifyTrust(nullptr,&action,&data)==ERROR_SUCCESS) {
        auto provider=WTHelperProvDataFromStateData(data.hWVTStateData);
        auto signer=provider?WTHelperGetProvSignerFromChain(provider,0,FALSE,0):nullptr;
        auto cert=signer?WTHelperGetProvCertFromChain(signer,0):nullptr;
        wchar_t name[256]={};
        if(cert && cert->pCert && CertGetNameStringW(cert->pCert,CERT_NAME_ATTR_TYPE,0,
            (void*)szOID_COMMON_NAME,name,256)>1 && !wcscmp(name,L"Microsoft Corporation")) valid=true;
    }
    data.dwStateAction=WTD_STATEACTION_CLOSE;
    WinVerifyTrust(nullptr,&action,&data);
    if(!valid) return false;
    DWORD ignored=0,len=GetFileVersionInfoSizeW(path.c_str(),&ignored);
    if(!len || len>1024*1024) return false;
    std::vector<BYTE> buf(len);
    struct Translation { WORD language,page; } *table=nullptr;
    UINT size=0;
    if(!GetFileVersionInfoW(path.c_str(),0,len,buf.data()) ||
        !VerQueryValueW(buf.data(),L"\\VarFileInfo\\Translation",(void**)&table,&size)) return false;
    for(UINT i=0;i<size/sizeof(Translation);++i) {
        wchar_t key[96], *value=nullptr;
        swprintf(key,96,L"\\StringFileInfo\\%04x%04x\\OriginalFilename",table[i].language,table[i].page);
        UINT chars=0;
        if(VerQueryValueW(buf.data(),key,(void**)&value,&chars) && chars && !_wcsicmp(value,c.original)) return true;
    }
    return false;
}

struct Transfer {
    std::atomic<bool> cancel{false};
    std::atomic<int> phase{0};
    steady_clock::time_point deadline;
    void check() {
        require(!cancel,L"Загрузка отменена.");
        require(steady_clock::now()<deadline,L"Истекло время загрузки. Проверьте интернет и повторите.");
    }
};
bool allowed(const wstring& host) {
    return !_wcsicmp(host.c_str(),L"go.microsoft.com") ||
        !_wcsicmp(host.c_str(),L"download.visualstudio.microsoft.com") ||
        !_wcsicmp(host.c_str(),L"download.microsoft.com") ||
        !_wcsicmp(host.c_str(),L"msedge.sf.dl.delivery.mp.microsoft.com");
}
void download(const Component& c,HANDLE output,Transfer& tx) {
    constexpr auto fail=L"Не удалось скачать установщик Microsoft. Проверьте интернет, дату и доступ к серверам Microsoft.";
    Http session(WinHttpOpen(L"SR Desktop",WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,nullptr,nullptr,0),WinHttpCloseHandle);
    require(session && WinHttpSetTimeouts(session.get(),10000,10000,15000,15000),fail);
    wstring url=c.url;
    tx.deadline=steady_clock::now()+minutes(3);
    for(int step=0;step<6;step++) {
        tx.check();
        URL_COMPONENTS u={sizeof u};
        u.dwHostNameLength=u.dwUrlPathLength=u.dwUserNameLength=u.dwPasswordLength=u.dwExtraInfoLength=DWORD(-1);
        require(WinHttpCrackUrl(url.c_str(),0,0,&u) && u.nScheme==INTERNET_SCHEME_HTTPS && u.nPort==443 &&
            !u.dwUserNameLength && !u.dwPasswordLength && u.dwHostNameLength && u.dwUrlPathLength,fail);
        wstring host(u.lpszHostName,u.dwHostNameLength),path(u.lpszUrlPath,u.dwUrlPathLength);
        if(u.dwExtraInfoLength) path.append(u.lpszExtraInfo,u.dwExtraInfoLength);
        require(allowed(host),L"Неизвестный адрес загрузки. Обновите SR Desktop.");
        Http conn(WinHttpConnect(session.get(),host.c_str(),443,0),WinHttpCloseHandle);
        require(bool(conn),fail);
        Http req(WinHttpOpenRequest(conn.get(),L"GET",path.c_str(),nullptr,nullptr,nullptr,WINHTTP_FLAG_SECURE),WinHttpCloseHandle);
        DWORD policy=WINHTTP_OPTION_REDIRECT_POLICY_NEVER,status=0,len=sizeof status;
        require(req && WinHttpSetOption(req.get(),WINHTTP_OPTION_REDIRECT_POLICY,&policy,sizeof policy) &&
            WinHttpSendRequest(req.get(),nullptr,0,nullptr,0,0,0) && WinHttpReceiveResponse(req.get(),nullptr) &&
            WinHttpQueryHeaders(req.get(),WINHTTP_QUERY_STATUS_CODE|WINHTTP_QUERY_FLAG_NUMBER,nullptr,&status,&len,nullptr),fail);
        if(status==301 || status==302 || status==303 || status==307 || status==308) {
            wchar_t next[4096]; len=sizeof next;
            require(WinHttpQueryHeaders(req.get(),WINHTTP_QUERY_LOCATION,nullptr,next,&len,nullptr),fail);
            url=next; continue;
        }
        require(status==200,fail);
        BYTE block[65536];
        DWORD total=0;
        for(;;) {
            DWORD read=0,written=0;
            tx.check();
            require(WinHttpReadData(req.get(),block,sizeof block,&read),fail);
            if(!read) break;
            total+=read;
            require(total<=16*1024*1024,L"Превышен допустимый размер веб-установщика.");
            require(WriteFile(output,block,read,&written,nullptr) && written==read,L"Не удалось записать установщик. Проверьте место на диске.");
        }
        require(total>0 && FlushFileBuffers(output),fail);
        return;
    }
    throw Error{fail};
}

constexpr auto storageError=L"Не удалось подготовить файлы SR Desktop. Проверьте доступ к локальным данным и свободное место.";
struct LockedFolder {
    wstring path;
    File lock;
    explicit LockedFolder(wstring dir):path(dir) {
        if(!CreateDirectoryW(path.c_str(),nullptr)) require(GetLastError()==ERROR_ALREADY_EXISTS,storageError);
        lock.reset(CreateFileW(path.c_str(),FILE_READ_ATTRIBUTES,FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,
            OPEN_EXISTING,FILE_FLAG_OPEN_REPARSE_POINT|FILE_FLAG_BACKUP_SEMANTICS,nullptr));
        BY_HANDLE_FILE_INFORMATION info{};
        require(GetFileInformationByHandle(lock.get(),&info) && (info.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY) &&
            !(info.dwFileAttributes&FILE_ATTRIBUTE_REPARSE_POINT),storageError);
    }
};
wstring baseDir() {
    PWSTR root=nullptr;
    require(SUCCEEDED(SHGetKnownFolderPath(FOLDERID_LocalAppData,0,nullptr,&root)),storageError);
    wstring path=root; CoTaskMemFree(root);
    require(path.size()<MAX_PATH-110 && path.size()>2 && path[1]==L':',storageError);
    for(size_t i=path.find(L'\\',3);;i=path.find(L'\\',i+1)) {
        DWORD attr=GetFileAttributesW(path.substr(0,i).c_str());
        require(attr!=INVALID_FILE_ATTRIBUTES && !(attr&FILE_ATTRIBUTE_REPARSE_POINT),storageError);
        if(i==wstring::npos) break;
    }
    return path+L"\\SRDesktopHost";
}
wstring uniqueName() {
    GUID id; wchar_t buf[42];
    require(SUCCEEDED(CoCreateGuid(&id)) && StringFromGUID2(id,buf,42),storageError);
    return buf;
}
File openLocked(const wstring& path) {
    File file(CreateFileW(path.c_str(),GENERIC_READ,FILE_SHARE_READ,nullptr,OPEN_EXISTING,FILE_FLAG_OPEN_REPARSE_POINT,nullptr));
    BY_HANDLE_FILE_INFORMATION info{};
    require(GetFileInformationByHandle(file.get(),&info) && !(info.dwFileAttributes&FILE_ATTRIBUTE_REPARSE_POINT),storageError);
    return file;
}
struct Installer {
    LockedFolder dir;
    wstring path;
    bool owned=false;
    Installer(const LockedFolder& root,const Component& c):dir(root.path+L"\\"+uniqueName()),path(dir.path+L"\\"+c.filename) {}
    ~Installer() {
        if(owned) DeleteFileW(path.c_str());
        dir.lock.reset();
        RemoveDirectoryW(dir.path.c_str());
    }
    File fetch(const Component& c,Transfer& tx) {
        File out(CreateFileW(path.c_str(),GENERIC_WRITE,0,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr));
        require(out.get()!=INVALID_HANDLE_VALUE,storageError);
        owned=true;
        download(c,out.get(),tx);
        out.reset();
        File locked=openLocked(path);
        tx.phase=1;
        require(trusted(path,locked.get(),c),L"Не подтверждены подпись Microsoft или тип установщика. Файл не запущен. Проверьте дату, сертификаты и доступ в интернет.");
        tx.check();
        return locked;
    }
};
enum class Result { ready,reboot };
Result outcome(DWORD code,State after) {
    if(code==3010 || code==1641) return Result::reboot;
    if(code==ERROR_CANCELLED || code==1602) throw Error{L"Установка отменена. Откройте SR Desktop, когда будете готовы продолжить."};
    if(code && code!=1638) throw Error{L"Установщик Microsoft завершился с кодом "+std::to_wstring(code)+L". Проверьте права и подключение к интернету."};
    require(after==State::ready,L"После установки не удалось подтвердить наличие компонента. Перезапустите Windows и повторите проверку.");
    return Result::ready;
}
#ifndef SR_BOOT_TEST
Result install(const LockedFolder& root,const Component& c,Transfer& tx) {
    Installer file(root,c);
    File locked=file.fetch(c,tx);
    tx.phase=2;
    tx.check();
    SHELLEXECUTEINFOW info={sizeof info};
    info.fMask=SEE_MASK_NOCLOSEPROCESS|SEE_MASK_NOASYNC|SEE_MASK_FLAG_NO_UI;
    info.lpVerb=c.elevate?L"runas":L"open";
    info.lpFile=file.path.c_str(); info.lpParameters=c.arguments;
    info.lpDirectory=file.dir.path.c_str(); info.nShow=SW_SHOWNORMAL;
    if(!ShellExecuteExW(&info)) {
        DWORD error=GetLastError();
        if(error==ERROR_CANCELLED) throw Error{L"Пользователь отменил установку."};
        throw Error{L"Не удалось запустить установщик Microsoft. Код "+std::to_wstring(error)};
    }
    File process(info.hProcess);
    DWORD code;
    if(!process || WaitForSingleObject(process.get(),30*60*1000)!=WAIT_OBJECT_0 || !GetExitCodeProcess(process.get(),&code)) {
        file.owned=false; // Never remove or kill a potentially running installer.
        throw Error{L"Не удалось дождаться завершения установки. Дождитесь закрытия установщика Microsoft и откройте SR Desktop ещё раз."};
    }
    return outcome(code,detect(c));
}
#else
Result install(const LockedFolder&,const Component&,Transfer&);
#endif

constexpr auto setupProperty=L"SRDesktop.Dependencies.Dialog";
HRESULT CALLBACK markSetup(HWND hwnd,UINT msg,WPARAM,LPARAM,LONG_PTR) {
    if(msg==TDN_CREATED) SetPropW(hwnd,setupProperty,reinterpret_cast<HANDLE>(1));
    if(msg==TDN_DESTROYED) RemovePropW(hwnd,setupProperty);
    return S_OK;
}
BOOL CALLBACK activateSetup(HWND hwnd,LPARAM) {
    if(!GetPropW(hwnd,setupProperty)) return TRUE;
    if(IsIconic(hwnd)) ShowWindowAsync(hwnd,SW_RESTORE);
    SetForegroundWindow(hwnd);
    return FALSE;
}
struct Progress {
    const Component& component;
    Transfer tx;
    std::future<Result> task;
    int shown=-1;
    bool cancelled=false;
    const LockedFolder& root;
    Progress(const Component& c,const LockedFolder& f):component(c),root(f) {}
    static HRESULT CALLBACK callback(HWND hwnd,UINT msg,WPARAM wp,LPARAM,LONG_PTR param) {
        auto& p=*reinterpret_cast<Progress*>(param);
        markSetup(hwnd,msg,0,0,0);
        if(msg==TDN_CREATED) {
            try {
                p.task=std::async(std::launch::async,[&p] {
                    HRESULT hr=CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);
                    struct Com { HRESULT hr; ~Com(){if(SUCCEEDED(hr)) CoUninitialize();} } com{hr};
                    return install(p.root,p.component,p.tx);
                });
            } catch(...) { PostMessageW(hwnd,TDM_CLICK_BUTTON,IDCANCEL,0); return S_OK; }
            SendMessageW(hwnd,TDM_SET_PROGRESS_BAR_MARQUEE,TRUE,30);
        } else if(msg==TDN_TIMER && p.task.valid()) {
            if(p.task.wait_for(milliseconds(0))==std::future_status::ready) {
                SendMessageW(hwnd,TDM_ENABLE_BUTTON,IDCANCEL,TRUE);
                SendMessageW(hwnd,TDM_CLICK_BUTTON,IDCANCEL,0);
            } else {
                int phase=p.tx.phase;
                if(!p.cancelled && phase!=p.shown) {
                    p.shown=phase;
                    if(phase==2) SendMessageW(hwnd,TDM_ENABLE_BUTTON,IDCANCEL,FALSE);
                    const wchar_t* text=phase==0?L"Скачиваем с сайта Microsoft…":phase==1?
                        L"Проверяем цифровую подпись Microsoft…":L"Идёт установка. Дождитесь её окончания.";
                    SendMessageW(hwnd,TDM_SET_ELEMENT_TEXT,TDE_CONTENT,(LPARAM)text);
                }
            }
        } else if(msg==TDN_BUTTON_CLICKED && wp==IDCANCEL &&
                    p.task.valid() && p.task.wait_for(milliseconds(0))!=std::future_status::ready) {
            if(p.tx.phase<2) {
                p.tx.cancel=true; p.cancelled=true;
                SendMessageW(hwnd,TDM_SET_ELEMENT_TEXT,TDE_CONTENT,(LPARAM)L"Отменяем загрузку…");
            } else {
                SendMessageW(hwnd,TDM_SET_ELEMENT_TEXT,TDE_CONTENT,(LPARAM)L"Установка уже началась. Дождитесь завершения установщика Microsoft.");
            }
            return S_FALSE;
        }
        return S_OK;
    }
    Result run() {
        TASKDIALOGCONFIG d={sizeof d};
        d.dwFlags=TDF_CALLBACK_TIMER|TDF_SHOW_MARQUEE_PROGRESS_BAR|TDF_ALLOW_DIALOG_CANCELLATION;
        d.dwCommonButtons=TDCBF_CANCEL_BUTTON;
        d.pszWindowTitle=title; d.pszMainInstruction=component.name;
        d.pszContent=L"Подготовка к загрузке…"; d.pfCallback=callback; d.lpCallbackData=(LONG_PTR)this;
        require(SUCCEEDED(TaskDialogIndirect(&d,nullptr,nullptr,nullptr)) && task.valid(),L"Не удалось показать ход установки.");
        return task.get();
    }
};

bool consent(const Plan& missing) {
    wstring text=L"Для работы SR Desktop нужны следующие компоненты:\n";
    for(auto c:missing) text+=wstring(L"\n•  ")+c->name;
    text+=L"\n\nSR Desktop скачает их с сайта Microsoft, проверит подпись и запустит установку. Потребуется интернет. Windows может запросить права администратора или перезагрузку.";
    TASKDIALOG_BUTTON buttons[]={{100,L"Скачать и установить"},{IDCANCEL,L"Отмена"}};
    TASKDIALOGCONFIG d={sizeof d};
    d.pszWindowTitle=title; d.pszMainInstruction=L"Подготовка SR Desktop";
    d.pfCallback=markSetup;
    d.pszContent=text.c_str(); d.pszMainIcon=TD_INFORMATION_ICON;
    d.pButtons=buttons; d.cButtons=2; d.nDefaultButton=IDCANCEL;
    d.dwFlags=TDF_ALLOW_DIALOG_CANCELLATION;
    d.cxWidth=300;
    int choice=0;
    require(SUCCEEDED(TaskDialogIndirect(&d,&choice,nullptr,nullptr)),L"Не удалось открыть окно установки.");
    return choice==100;
}

#ifndef SR_BOOT_TEST
int runDesktop(const LockedFolder& root,bool preview) {
    auto resource=FindResourceW(nullptr,MAKEINTRESOURCEW(101),RT_RCDATA);
    DWORD size=SizeofResource(nullptr,resource);
    auto bytes=(const BYTE*)LockResource(LoadResource(nullptr,resource));
    require(bytes && size>1024 && size<8*1024*1024,L"Повреждены файлы SR Desktop.");
    BYTE hash[32]; DWORD length=sizeof hash;
    require(CryptHashCertificate2(L"SHA256",0,nullptr,bytes,size,hash,&length),storageError);
    wstring path=root.path+L"\\Desktop-";
    for(int i=0;i<16;++i) {wchar_t part[3]; swprintf(part,3,L"%02x",hash[i]); path+=part;}
    path+=L".dll";
    if(GetFileAttributesW(path.c_str())==INVALID_FILE_ATTRIBUTES) {
        auto tmp=root.path+L"\\"+uniqueName()+L".tmp";
        File out(CreateFileW(tmp.c_str(),GENERIC_WRITE,0,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr));
        require(out.get()!=INVALID_HANDLE_VALUE,storageError);
        DWORD written=0;
        bool ok=WriteFile(out.get(),bytes,size,&written,nullptr) && written==size && FlushFileBuffers(out.get());
        out.reset();
        if(!ok || !MoveFileW(tmp.c_str(),path.c_str())) {
            DeleteFileW(tmp.c_str());
            require(ok && GetFileAttributesW(path.c_str())!=INVALID_FILE_ATTRIBUTES,storageError);
        }
    }
    File locked=openLocked(path);
    std::vector<BYTE> actual(size);
    DWORD read=0;
    LARGE_INTEGER len;
    require(GetFileSizeEx(locked.get(),&len) && len.QuadPart==size && ReadFile(locked.get(),actual.data(),size,&read,nullptr)
        && read==size && !memcmp(bytes,actual.data(),size),L"Повреждён локальный модуль SR Desktop. Обратитесь в поддержку.");
    HMODULE shim=LoadLibraryExW(L"mscoree.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
    using Bind=HRESULT (WINAPI*)(LPCWSTR,LPCWSTR,DWORD,REFCLSID,REFIID,LPVOID*);
    auto bind=shim?(Bind)GetProcAddress(shim,"CorBindToRuntimeEx"):nullptr;
    ICLRRuntimeHost* host=nullptr;
    constexpr auto failed=L"Не удалось запустить .NET Framework 4.8. Проверьте установку компонента и перезапустите Windows.";
    require(bind && SUCCEEDED(bind(L"v4.0.30319",L"wks",0,CLSID_CLRRuntimeHost,IID_ICLRRuntimeHost,(void**)&host)),failed);
    DWORD result=1;
    HRESULT hr=host->Start();
    if(SUCCEEDED(hr)) hr=host->ExecuteInDefaultAppDomain(path.c_str(),L"DesktopEntry",L"Run",preview?L"--preview":L"",&result);
    host->Release();
    if(FAILED(hr)) throw Error{wstring(failed)+L"\nКод "+std::to_wstring((unsigned)hr)};
    return (int)result;
}
int WINAPI wWinMain(HINSTANCE,HINSTANCE,PWSTR,int) {
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32|LOAD_LIBRARY_SEARCH_USER_DIRS);
    SetProcessDPIAware();
    bool preview=__argc==2 && !wcscmp(__wargv[1],L"--preview");
    if(!preview && __argc!=1) return 2;
    try {
        require(!IsUserAnAdmin() || preview,L"Запустите SR Desktop без прав администратора.");
        require(IsWindows10OrGreater() && IsProcessorFeaturePresent(38),L"Нужны Windows 10 x64 или новее и процессор с SSE4.2.");
        LockedFolder root(baseDir());
        File mutex(CreateMutexW(nullptr,FALSE,L"Local\\SRDesktopDependencies"));
        if(mutex && GetLastError()==ERROR_ALREADY_EXISTS) {
            EnumWindows(activateSetup,0);
            return 0;
        }
        require(bool(mutex),storageError);
        if(!preview) {
            auto missing=plan(detect(net),detect(web));
            if(!missing.empty() && !consent(missing)) return 1;
            for(auto c:missing) {
                if(detect(*c)==State::ready) continue;
                try {
                    if(Progress(*c,root).run()==Result::reboot) {
                        MessageBoxW(nullptr,L"Для завершения установки перезагрузите Windows и снова откройте SR Desktop. Проверка продолжится автоматически.",title,MB_ICONINFORMATION);
                        return 0;
                    }
                } catch(const Error& e) {throw Error{wstring(c->name)+L"\n\n"+e.text};}
            }
            if(!missing.empty())
                require(plan(detect(net),detect(web)).empty(),L"Не все компоненты готовы. Повторите запуск.");
        }
        mutex.reset();
        return runDesktop(root,preview);
    } catch(const Error& e) {
        MessageBoxW(nullptr,e.text.c_str(),title,MB_ICONWARNING);
    } catch(...) {MessageBoxW(nullptr,L"Не удалось подготовить SR Desktop. Повторите запуск.",title,MB_ICONERROR);}
    return 4;
}
#endif
