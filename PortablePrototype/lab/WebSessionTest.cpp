#include "webview2_host.h"
#include <chrono>
#include <condition_variable>
#include <cstdio>
#include <cstdlib>
#include <ctime>
#include <deque>
#include <map>
#include <memory>
#include <mutex>
#include <vector>

namespace winapk::host {
using wv2::ComPtr;
constexpr DWORD kCookieWaitMs = 3000;
const wchar_t kHostClass[] = L"STATIC";
void register_host_class() {}
std::wstring g_folder;
struct View { bool ready; ComPtr<ICoreWebView2> wv; };
std::map<int,View*> g_views;
#include "bridge.inc"

// Use a real NavigationStarting callback, without sending a network request.
HANDLE started = CreateEventW(nullptr, TRUE, FALSE, nullptr);
HANDLE answered = CreateEventW(nullptr, TRUE, FALSE, nullptr);
HANDLE finished = CreateEventW(nullptr, TRUE, FALSE, nullptr);
View view{};
ComPtr<ICoreWebView2Controller> controller;
constexpr auto origin = L"https://probe.invalid/";
int test() {
    g_folder = _wgetenv(L"WEBVIEW2_USER_DATA_FOLDER");
    if (!wv2::post([] {
        HWND parent = CreateWindowW(L"STATIC", L"", WS_POPUP, 0,0,1,1,nullptr,nullptr,nullptr,nullptr);
        wv2::with_environment(g_folder, [parent](ICoreWebView2Environment* env) {
            if (!env || !parent) return;
            auto done = wv2::handler<ICoreWebView2CreateCoreWebView2ControllerCompletedHandler>(
                IID_ICoreWebView2CreateCoreWebView2ControllerCompletedHandler,
                [](HRESULT hr, ICoreWebView2Controller* c) -> HRESULT {
                    if (FAILED(hr) || !c) return E_FAIL;
                    controller = ComPtr<ICoreWebView2Controller>::retain(c);
                    c->get_CoreWebView2(view.wv.put());
                    auto v2 = view.wv.query<ICoreWebView2_2>(IID_ICoreWebView2_2);
                    ComPtr<ICoreWebView2CookieManager> manager;
                    if (!v2 || FAILED(v2->get_CookieManager(manager.put()))) return E_FAIL;
                    view.ready = true;
                    g_views[1] = &view;
                    set_cookie_now(manager.get(), origin, L"synthetic=ok; Secure; HttpOnly");
                    auto nav = wv2::handler<ICoreWebView2NavigationStartingEventHandler>(
                        IID_ICoreWebView2NavigationStartingEventHandler,
                        [](ICoreWebView2*, ICoreWebView2NavigationStartingEventArgs* args) -> HRESULT {
                            args->put_Cancel(TRUE);
                            SetEvent(started);
                            if (WaitForSingleObject(answered,3000)==WAIT_OBJECT_0) SetEvent(finished);
                            return S_OK;
                        });
                    EventRegistrationToken token{};
                    view.wv->add_NavigationStarting(nav.get(), &token);
                    return view.wv->NavigateToString(L"<html>local</html>");
                });
            env->CreateCoreWebView2Controller(parent, done.get());
        });
    })) return 1;
    if (WaitForSingleObject(started,15000)!=WAIT_OBJECT_0) return 2;
    auto start = GetTickCount64();
    bool during = read_cookie(origin)==L"synthetic=ok";
    SetEvent(answered);
    auto ms = GetTickCount64()-start;
    bool after = read_cookie(origin)==L"synthetic=ok";
    bool isolated = read_cookie(L"https://other.invalid/").empty();
    printf("during=%d ms=%llu after=%d isolated=%d\n", during, ms, after, isolated);
    return during && after && isolated && WaitForSingleObject(finished,1000)==WAIT_OBJECT_0 ? 0 : 3;
}
}
int main() {
    int status = winapk::host::test();
    fflush(stdout);
    ExitProcess(status);
}
