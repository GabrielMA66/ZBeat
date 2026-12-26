#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <dwmapi.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <winrt/Windows.Graphics.Imaging.h>
#include <winrt/Windows.Media.Ocr.h>
#include <winrt/Windows.Globalization.h>
#include <winrt/Windows.Storage.Streams.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <algorithm>
#include <cstdint>
#include <memory>
#include <atomic>
#include <chrono>
#include <string>
#include <vector>

using namespace winrt;
using namespace winrt::Windows::Graphics;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;

// All exports run on one dedicated managed worker thread. No input, hooks,
// process-memory access, network, permission changes, or monitor capture.
struct Apartment {
    Apartment() { init_apartment(apartment_type::multi_threaded); }
    ~Apartment() { uninit_apartment(); }
};

struct FrameInfo {
    int sourceWidth, sourceHeight, cropX, cropY, cropWidth, cropHeight;
    int imageWidth, imageHeight;
    int64_t sourceTime100ns;
};
static_assert(sizeof(FrameInfo) == 40);

struct OcrWordInfo {
    float x, y, width, height;
    int textOffset, textLength, line;
};
static_assert(sizeof(OcrWordInfo) == 28);

struct CaptureDiagnostics {
    int64_t arrivals = 0, lastArrival100ns = 0, dequeued = 0, drained = 0;
    int64_t emptyReads = 0, duplicateFrames = 0, poolRecreates = 0;
    double waitMs = 0, gpuReadbackMs = 0, cpuCopyMs = 0;
};
static_assert(sizeof(CaptureDiagnostics) == 80);

static int64_t qpc100ns() noexcept {
    LARGE_INTEGER counter{}, frequency{};
    QueryPerformanceCounter(&counter);
    QueryPerformanceFrequency(&frequency);
    return int64_t(double(counter.QuadPart) * 10000000.0 / double(frequency.QuadPart));
}

// The callback owns only this signal, never the capture object or D3D context.
// A callback already in flight can therefore finish safely after event revocation.
struct FrameSignal {
    HANDLE ready = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    std::atomic<int64_t> arrivals{0}, lastArrival100ns{0};
    FrameSignal() { if (!ready) throw_last_error(); }
    ~FrameSignal() { if (ready) CloseHandle(ready); }
};

struct WuwaCaptureNative {
    Apartment apartment;
    HWND window;
    DWORD pid = 0;
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    com_ptr<ID3D11Texture2D> staging;
    IDirect3DDevice directDevice{nullptr};
    GraphicsCaptureItem item{nullptr};
    Direct3D11CaptureFramePool pool{nullptr};
    GraphicsCaptureSession session{nullptr};
    SizeInt32 size{};
    int stageWidth = 0, stageHeight = 0;
    int64_t lastTime = -1;
    std::shared_ptr<FrameSignal> signal = std::make_shared<FrameSignal>();
    Direct3D11CaptureFramePool::FrameArrived_revoker arrivalRevoker;
    CaptureDiagnostics diagnostics{};

    explicit WuwaCaptureNative(HWND hwnd) : window(hwnd) {
        if (!IsWindow(window) || GetForegroundWindow() != window)
            throw hresult_error(E_INVALIDARG, L"Game must be foreground when capture starts.");
        GetWindowThreadProcessId(window, &pid);
        if (!GraphicsCaptureSession::IsSupported())
            throw hresult_error(E_NOTIMPL, L"Windows Graphics Capture is unavailable.");
        check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION,
            device.put(), nullptr, context.put()));
        auto dxgi = device.as<IDXGIDevice>();
        com_ptr<IInspectable> inspectable;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dxgi.get(), inspectable.put()));
        directDevice = inspectable.as<IDirect3DDevice>();
        auto interop = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        check_hresult(interop->CreateForWindow(window, guid_of<GraphicsCaptureItem>(), put_abi(item)));
        size = item.Size();
        pool = Direct3D11CaptureFramePool::CreateFreeThreaded(directDevice,
            DirectXPixelFormat::B8G8R8A8UIntNormalized, 2, size);
        arrivalRevoker = pool.FrameArrived(auto_revoke, [state = signal](auto const&, auto const&) {
            state->lastArrival100ns.store(qpc100ns(), std::memory_order_relaxed);
            state->arrivals.fetch_add(1, std::memory_order_release);
            SetEvent(state->ready);
        });
        session = pool.CreateCaptureSession(item);
        // Keep the OS capture indicator and its default privacy behavior.
        session.StartCapture();
    }

    ~WuwaCaptureNative() {
        arrivalRevoker.revoke();
        try { if (session) session.Close(); } catch (...) {}
        try { if (pool) pool.Close(); } catch (...) {}
    }

    CaptureDiagnostics snapshot() const noexcept {
        auto result = diagnostics;
        result.arrivals = signal->arrivals.load(std::memory_order_acquire);
        result.lastArrival100ns = signal->lastArrival100ns.load(std::memory_order_relaxed);
        return result;
    }

    void refresh_pool() {
        DWORD currentPid = 0;
        GetWindowThreadProcessId(window, &currentPid);
        if (!IsWindow(window) || currentPid != pid || IsIconic(window) || GetForegroundWindow() != window)
            throw hresult_error(E_HANDLE, L"Original foreground game window is unavailable.");
        pool.Recreate(directDevice, DirectXPixelFormat::B8G8R8A8UIntNormalized, 2, size);
        ++diagnostics.poolRecreates;
        // Keep lastTime: refreshed frames still need a strictly newer native
        // SystemRelativeTime. No cached image gains a new source timestamp.
    }

    int next(uint8_t* output, int capacity, int waitMs, FrameInfo& info, bool fullWindow) {
        diagnostics.waitMs = diagnostics.gpuReadbackMs = diagnostics.cpuCopyMs = 0;
        DWORD currentPid = 0;
        GetWindowThreadProcessId(window, &currentPid);
        if (!IsWindow(window) || currentPid != pid || IsIconic(window))
            throw hresult_error(E_HANDLE, L"Game window closed, changed, or minimized.");
        if (GetForegroundWindow() != window) return 0;
        auto frame = pool.TryGetNextFrame();
        if (!frame) {
            const auto begin = qpc100ns();
            auto wait = WaitForSingleObject(signal->ready, DWORD(std::clamp(waitMs, 0, 16)));
            diagnostics.waitMs = (qpc100ns() - begin) / 10000.0;
            if (wait == WAIT_FAILED) throw_last_error();
            if (GetForegroundWindow() != window) return 0;
            frame = pool.TryGetNextFrame();
            if (!frame) { ++diagnostics.emptyReads; return 0; }
        }
        ++diagnostics.dequeued;
        // Drain queued older frames; never manufacture a new timestamp for an old frame.
        for (int i = 0; i < 2; ++i) {
            auto newer = pool.TryGetNextFrame();
            if (!newer) break;
            ++diagnostics.dequeued;
            ++diagnostics.drained;
            frame.Close();
            frame = newer;
        }
        auto frameSize = frame.ContentSize();
        if (frameSize.Width != size.Width || frameSize.Height != size.Height) {
            frame.Close();
            size = frameSize;
            pool.Recreate(directDevice, DirectXPixelFormat::B8G8R8A8UIntNormalized, 2, size);
            ++diagnostics.poolRecreates;
            return 0;
        }
        const auto timestamp = frame.SystemRelativeTime().count();
        if (timestamp <= lastTime) { frame.Close(); ++diagnostics.duplicateFrames; return 0; }
        // OCR intentionally runs more slowly than gameplay. A two-buffer pool
        // can fill while OCR is busy; discard that backlog before CPU readback,
        // then wait for a genuinely new frame rather than relaxing click leases.
        if (fullWindow && qpc100ns() - timestamp > 800000) { frame.Close(); return 0; }
        auto access = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        com_ptr<ID3D11Texture2D> texture;
        check_hresult(access->GetInterface(guid_of<ID3D11Texture2D>(), texture.put_void()));
        D3D11_TEXTURE2D_DESC desc{};
        texture->GetDesc(&desc);

        RECT client{}, bounds{};
        POINT origin{};
        if (!GetClientRect(window, &client) || !ClientToScreen(window, &origin))
            throw hresult_error(E_FAIL, L"Unable to read the game client rectangle.");
        check_hresult(DwmGetWindowAttribute(window, DWMWA_EXTENDED_FRAME_BOUNDS, &bounds, sizeof(bounds)));
        if (abs(size.Width - (bounds.right - bounds.left)) > 2 ||
            abs(size.Height - (bounds.bottom - bounds.top)) > 2)
            throw hresult_error(E_FAIL, L"Capture bounds do not match the game window; refusing incorrect coordinates.");
        info.sourceWidth = client.right;
        info.sourceHeight = client.bottom;
        if (info.sourceWidth < 640 || info.sourceHeight < 360)
            throw hresult_error(E_INVALIDARG, L"Game window is too small.");
        info.cropX = fullWindow ? 0 : int(info.sourceWidth * .16);
        info.cropY = fullWindow ? 0 : int(info.sourceHeight * .14);
        info.cropWidth = fullWindow ? info.sourceWidth : int(info.sourceWidth * .68);
        info.cropHeight = fullWindow ? info.sourceHeight : int(info.sourceHeight * .66);
        int x = origin.x - bounds.left + info.cropX;
        int y = origin.y - bounds.top + info.cropY;
        if (x < 0 || y < 0 || x + info.cropWidth > int(desc.Width) || y + info.cropHeight > int(desc.Height))
            throw hresult_error(E_INVALIDARG, L"Track crop falls outside the captured frame.");
        info.imageWidth = fullWindow ? std::min(1280, info.sourceWidth) : 896;
        info.imageHeight = std::max(1, int(double(info.imageWidth) * info.cropHeight / info.cropWidth + .5));
        if (int64_t(info.imageWidth) * info.imageHeight * 4 > capacity)
            throw hresult_error(E_INVALIDARG, L"Captured image exceeds the bounded buffer.");
        info.sourceTime100ns = timestamp;

        if (!staging || stageWidth != info.cropWidth || stageHeight != info.cropHeight) {
            staging = nullptr;
            D3D11_TEXTURE2D_DESC stage{};
            stage.Width = info.cropWidth; stage.Height = info.cropHeight;
            stage.MipLevels = 1; stage.ArraySize = 1;
            stage.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            stage.SampleDesc.Count = 1;
            stage.Usage = D3D11_USAGE_STAGING;
            stage.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            check_hresult(device->CreateTexture2D(&stage, nullptr, staging.put()));
            stageWidth = info.cropWidth; stageHeight = info.cropHeight;
        }
        D3D11_BOX box{UINT(x), UINT(y), 0, UINT(x + info.cropWidth), UINT(y + info.cropHeight), 1};
        const auto readbackStart = qpc100ns();
        context->CopySubresourceRegion(staging.get(), 0, 0, 0, 0, texture.get(), 0, &box);
        D3D11_MAPPED_SUBRESOURCE mapped{};
        check_hresult(context->Map(staging.get(), 0, D3D11_MAP_READ, 0, &mapped));
        const auto copyStart = qpc100ns();
        diagnostics.gpuReadbackMs = (copyStart - readbackStart) / 10000.0;
        // Include side lanes and the whole ship/ring after A/D movement. Preserve
        // roughly the previous pixel density while still excluding side HUD keys.
        for (int row = 0; row < info.imageHeight; ++row) {
            auto source = reinterpret_cast<uint32_t*>(static_cast<uint8_t*>(mapped.pData) +
                (row * info.cropHeight / info.imageHeight) * mapped.RowPitch);
            auto dest = reinterpret_cast<uint32_t*>(output + row * info.imageWidth * 4);
            for (int col = 0; col < info.imageWidth; ++col)
                dest[col] = source[col * info.cropWidth / info.imageWidth] | 0xff000000u;
        }
        context->Unmap(staging.get(), 0);
        diagnostics.cpuCopyMs = (qpc100ns() - copyStart) / 10000.0;
        frame.Close();
        if (GetForegroundWindow() != window) return 0;
        lastTime = timestamp;
        return 1;
    }
};

static void error_text(wchar_t* out, int length, wchar_t const* message) noexcept {
    if (out && length > 0) wcsncpy_s(out, size_t(length), message, _TRUNCATE);
}

extern "C" __declspec(dllexport) int __cdecl wr_api_version() noexcept { return 5; }

// Windows OCR is local and read-only. Never downloads a model, installs a
// language, or changes a system setting. The caller runs on an MTA worker.
extern "C" __declspec(dllexport) int __cdecl wr_ocr_image(uint8_t const* pixels, int width, int height,
    OcrWordInfo* words, int wordCapacity, int* wordCount, wchar_t* text, int textCapacity,
    wchar_t* error, int errorLength) noexcept {
    if (!pixels || !words || !wordCount || !text || width <= 0 || height <= 0 ||
        width > 4096 || height > 4096 || wordCapacity <= 0 || textCapacity <= 0) return E_INVALIDARG;
    *wordCount = 0; text[0] = 0;
    try {
        Apartment apartment;
        using namespace winrt::Windows::Media::Ocr;
        using namespace winrt::Windows::Graphics::Imaging;
        using namespace winrt::Windows::Storage::Streams;
        auto engine = OcrEngine::TryCreateFromLanguage(winrt::Windows::Globalization::Language(L"zh-Hans"));
        if (!engine) throw hresult_error(E_NOTIMPL, L"Windows Simplified Chinese OCR is unavailable. No language or permission setting was changed.");
        if (width > int(OcrEngine::MaxImageDimension()) || height > int(OcrEngine::MaxImageDimension()))
            throw hresult_error(E_INVALIDARG, L"Image exceeds Windows OCR limits.");
        SoftwareBitmap bitmap(BitmapPixelFormat::Bgra8, width, height, BitmapAlphaMode::Ignore);
        DataWriter writer;
        writer.WriteBytes(array_view<uint8_t const>(pixels, pixels + int64_t(width) * height * 4));
        bitmap.CopyFromBuffer(writer.DetachBuffer());
        auto operation = engine.RecognizeAsync(bitmap);
        if (operation.wait_for(std::chrono::seconds(2)) == winrt::Windows::Foundation::AsyncStatus::Started) {
            operation.Cancel();
            throw hresult_error(E_ABORT, L"OCR timed out without sending input.");
        }
        auto result = operation.get();
        std::wstring joined;
        std::vector<OcrWordInfo> output;
        int lineIndex = 0;
        for (auto const& line : result.Lines()) {
            for (auto const& word : line.Words()) {
                auto value = word.Text();
                auto box = word.BoundingRect();
                output.push_back({box.X, box.Y, box.Width, box.Height, int(joined.size()), int(value.size()), lineIndex});
                joined.append(value.c_str(), value.size());
            }
            ++lineIndex;
        }
        if (output.size() > size_t(wordCapacity) || joined.size() + 1 > size_t(textCapacity))
            throw hresult_error(E_BOUNDS, L"OCR result exceeds bounded buffers.");
        std::copy(output.begin(), output.end(), words);
        std::copy(joined.begin(), joined.end(), text);
        text[joined.size()] = 0; *wordCount = int(output.size());
        return 0;
    }
    catch (hresult_error const& e) { error_text(error, errorLength, e.message().c_str()); return e.code(); }
    catch (...) { error_text(error, errorLength, L"Unexpected local OCR failure."); return E_FAIL; }
}

extern "C" __declspec(dllexport) int __cdecl wr_create(HWND window, void** result, wchar_t* error, int length) noexcept {
    if (!result) return E_POINTER;
    *result = nullptr;
    try { *result = new WuwaCaptureNative(window); return 0; }
    catch (hresult_error const& e) { error_text(error, length, e.message().c_str()); return e.code(); }
    catch (...) { error_text(error, length, L"Unexpected capture initialization failure."); return E_FAIL; }
}

extern "C" __declspec(dllexport) int __cdecl wr_next(void* handle, uint8_t* output, int capacity, int waitMs,
    int fullWindow, FrameInfo* info, CaptureDiagnostics* diagnostics, wchar_t* error, int length) noexcept {
    if (!handle || !output || !info || !diagnostics || capacity <= 0) return E_POINTER;
    try {
        auto capture = static_cast<WuwaCaptureNative*>(handle);
        const auto result = capture->next(output, capacity, waitMs, *info, fullWindow != 0);
        *diagnostics = capture->snapshot();
        return result;
    }
    catch (hresult_error const& e) { error_text(error, length, e.message().c_str()); return e.code(); }
    catch (...) { error_text(error, length, L"Unexpected capture failure."); return E_FAIL; }
}

extern "C" __declspec(dllexport) int __cdecl wr_refresh_pool(void* handle, wchar_t* error, int length) noexcept {
    if (!handle) return E_POINTER;
    try { static_cast<WuwaCaptureNative*>(handle)->refresh_pool(); return 0; }
    catch (hresult_error const& e) { error_text(error, length, e.message().c_str()); return e.code(); }
    catch (...) { error_text(error, length, L"Unexpected frame-pool refresh failure."); return E_FAIL; }
}

extern "C" __declspec(dllexport) void __cdecl wr_destroy(void* handle) noexcept {
    delete static_cast<WuwaCaptureNative*>(handle);
}
