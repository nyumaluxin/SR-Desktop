// NavigationStarting waits for Android's shouldOverrideUrlLoading. Passport
// calls CookieManager synchronously inside it. A WebView2 callback cannot be
// re-entered, so run the hidden controller on its own STA in the same profile.
bool separate_session_thread() {
    static const bool enabled = std::getenv("SR_DESKTOP_MODEL") != nullptr;
    return enabled;
}

class SessionQueue {
    HANDLE wake = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    std::mutex lock;
    std::deque<std::function<void()>> pending;
    bool running = false;

    static DWORD WINAPI run(void* state) {
        auto& self = *static_cast<SessionQueue*>(state);
        if (FAILED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED))) {
            self.stop();
            return 1;
        }
        for (;;) {
            DWORD result = MsgWaitForMultipleObjectsEx(1, &self.wake, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
            if (result != WAIT_OBJECT_0 && result != WAIT_OBJECT_0 + 1) break;
            std::deque<std::function<void()>> batch;
            {
                std::lock_guard<std::mutex> hold(self.lock);
                batch.swap(self.pending);
            }
            for (auto& fn : batch) fn();
            MSG msg;
            while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
                if (msg.message == WM_QUIT) {
                    self.stop();
                    CoUninitialize();
                    return 0;
                }
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }
        self.stop();
        CoUninitialize();
        return 1;
    }

    void stop() {
        std::lock_guard<std::mutex> hold(lock);
        running = false;
        pending.clear();
        CloseHandle(wake);
        wake = nullptr;
    }

public:
    SessionQueue() {
        if (!wake) return;
        std::lock_guard<std::mutex> hold(lock);
        HANDLE worker = CreateThread(nullptr, 0, run, this, 0, nullptr);
        if (worker) {
            running = true;
            CloseHandle(worker);
        } else {
            CloseHandle(wake);
            wake = nullptr;
        }
    }
    bool post(std::function<void()> fn) {
        std::lock_guard<std::mutex> hold(lock);
        if (!running || pending.size() >= 256 || !SetEvent(wake)) return false;
        pending.push_back(std::move(fn));
        return true;
    }
};

bool session_post(std::function<void()> fn) {
    if (!separate_session_thread()) return wv2::post(std::move(fn));
    // One queue per runtime process. Like the view STA, it lives until process exit.
    static auto* queue = new SessionQueue();
    return queue->post(std::move(fn));
}
