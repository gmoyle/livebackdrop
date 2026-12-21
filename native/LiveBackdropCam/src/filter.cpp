#include "filter.h"
#include "convert.h"
#include <mmsystem.h>
#include <algorithm>

// ---------------------------------------------------------------------------
// Media types
// ---------------------------------------------------------------------------

DWORD FourccOf(PixelFormat f)
{
    switch (f)
    {
    case PixelFormat::NV12: return MakeFourcc('N', 'V', '1', '2');
    case PixelFormat::YUY2: return MakeFourcc('Y', 'U', 'Y', '2');
    default: return MakeFourcc('I', '4', '2', '0');
    }
}

WORD BitsOf(PixelFormat f) { return f == PixelFormat::YUY2 ? 16 : 12; }

DWORD ImageSize(PixelFormat f, int w, int h)
{
    return f == PixelFormat::YUY2 ? (DWORD)w * h * 2 : (DWORD)w * h * 3 / 2;
}

void FreeMediaTypeContents(AM_MEDIA_TYPE& mt)
{
    if (mt.cbFormat && mt.pbFormat) CoTaskMemFree(mt.pbFormat);
    mt.cbFormat = 0;
    mt.pbFormat = nullptr;
    if (mt.pUnk) { mt.pUnk->Release(); mt.pUnk = nullptr; }
}

void DeleteMediaType(AM_MEDIA_TYPE* mt)
{
    if (!mt) return;
    FreeMediaTypeContents(*mt);
    CoTaskMemFree(mt);
}

HRESULT CopyMediaType(AM_MEDIA_TYPE* dst, const AM_MEDIA_TYPE* src)
{
    *dst = *src;
    if (src->cbFormat)
    {
        dst->pbFormat = static_cast<BYTE*>(CoTaskMemAlloc(src->cbFormat));
        if (!dst->pbFormat) { dst->cbFormat = 0; return E_OUTOFMEMORY; }
        memcpy(dst->pbFormat, src->pbFormat, src->cbFormat);
    }
    if (dst->pUnk) dst->pUnk->AddRef();
    return S_OK;
}

HRESULT BuildMediaType(const VideoFormat& vf, AM_MEDIA_TYPE* mt)
{
    ZeroMemory(mt, sizeof(*mt));
    auto vih = static_cast<VIDEOINFOHEADER*>(CoTaskMemAlloc(sizeof(VIDEOINFOHEADER)));
    if (!vih) return E_OUTOFMEMORY;
    ZeroMemory(vih, sizeof(*vih));
    DWORD size = ImageSize(vf.format, vf.width, vf.height);
    vih->AvgTimePerFrame = vf.interval;
    vih->dwBitRate = (DWORD)std::min<int64_t>(0xFFFFFFFF, (int64_t)size * 8 * 10000000 / std::max<REFERENCE_TIME>(1, vf.interval));
    vih->bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    vih->bmiHeader.biWidth = vf.width;
    vih->bmiHeader.biHeight = vf.height;
    vih->bmiHeader.biPlanes = 1;
    vih->bmiHeader.biBitCount = BitsOf(vf.format);
    vih->bmiHeader.biCompression = FourccOf(vf.format);
    vih->bmiHeader.biSizeImage = size;

    mt->majortype = MEDIATYPE_Video;
    mt->subtype = FourccGuid(FourccOf(vf.format));
    mt->formattype = FORMAT_VideoInfo;
    mt->bFixedSizeSamples = TRUE;
    mt->bTemporalCompression = FALSE;
    mt->lSampleSize = size;
    mt->cbFormat = sizeof(VIDEOINFOHEADER);
    mt->pbFormat = reinterpret_cast<BYTE*>(vih);
    return S_OK;
}

bool ParseMediaType(const AM_MEDIA_TYPE* mt, VideoFormat* out)
{
    if (!mt || mt->majortype != MEDIATYPE_Video) return false;
    PixelFormat f;
    if (mt->subtype == FourccGuid(FourccOf(PixelFormat::NV12))) f = PixelFormat::NV12;
    else if (mt->subtype == FourccGuid(FourccOf(PixelFormat::YUY2))) f = PixelFormat::YUY2;
    else if (mt->subtype == FourccGuid(FourccOf(PixelFormat::I420)) || mt->subtype == FourccGuid(MakeFourcc('I', 'Y', 'U', 'V'))) f = PixelFormat::I420;
    else return false;

    const BITMAPINFOHEADER* bmi = nullptr;
    REFERENCE_TIME interval = 0;
    if (mt->formattype == FORMAT_VideoInfo && mt->cbFormat >= sizeof(VIDEOINFOHEADER) && mt->pbFormat)
    {
        auto v = reinterpret_cast<const VIDEOINFOHEADER*>(mt->pbFormat);
        bmi = &v->bmiHeader;
        interval = v->AvgTimePerFrame;
    }
    else if (mt->formattype == FORMAT_VideoInfo2 && mt->cbFormat >= sizeof(VIDEOINFOHEADER2) && mt->pbFormat)
    {
        auto v = reinterpret_cast<const VIDEOINFOHEADER2*>(mt->pbFormat);
        bmi = &v->bmiHeader;
        interval = v->AvgTimePerFrame;
    }
    if (!bmi) return false;
    int w = bmi->biWidth, h = std::abs((int)bmi->biHeight);
    if (w <= 0 || h <= 0 || (w & 1) || (h & 1) || w > 7680 || h > 4320) return false;
    out->format = f;
    out->width = w;
    out->height = h;
    out->interval = interval > 0 ? interval : 333333;
    return true;
}

// ---------------------------------------------------------------------------
// Enumerators
// ---------------------------------------------------------------------------

namespace
{
class PinEnum final : public IEnumPins
{
public:
    PinEnum(IPin* pin, ULONG pos = 0) : pin_(pin), pos_(pos) { pin_->AddRef(); g_objects++; }
    ~PinEnum() { pin_->Release(); g_objects--; }

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IEnumPins) { *ppv = static_cast<IEnumPins*>(this); AddRef(); return S_OK; }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return ++refs_; }
    STDMETHODIMP_(ULONG) Release() override { long r = --refs_; if (!r) delete this; return r; }

    STDMETHODIMP Next(ULONG c, IPin** pins, ULONG* fetched) override
    {
        if (!pins) return E_POINTER;
        ULONG n = 0;
        if (c > 0 && pos_ == 0) { pins[0] = pin_; pin_->AddRef(); pos_ = 1; n = 1; }
        if (fetched) *fetched = n;
        return n == c ? S_OK : S_FALSE;
    }
    STDMETHODIMP Skip(ULONG c) override { pos_ = std::min<ULONG>(1, pos_ + c); return pos_ == 1 && c ? S_OK : S_FALSE; }
    STDMETHODIMP Reset() override { pos_ = 0; return S_OK; }
    STDMETHODIMP Clone(IEnumPins** e) override
    {
        if (!e) return E_POINTER;
        *e = new (std::nothrow) PinEnum(pin_, pos_);
        return *e ? S_OK : E_OUTOFMEMORY;
    }

private:
    std::atomic<long> refs_{1};
    IPin* pin_;
    ULONG pos_;
};

class TypeEnum final : public IEnumMediaTypes
{
public:
    TypeEnum(std::vector<VideoFormat> formats, size_t pos = 0) : formats_(std::move(formats)), pos_(pos) { g_objects++; }
    ~TypeEnum() { g_objects--; }

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IEnumMediaTypes) { *ppv = static_cast<IEnumMediaTypes*>(this); AddRef(); return S_OK; }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return ++refs_; }
    STDMETHODIMP_(ULONG) Release() override { long r = --refs_; if (!r) delete this; return r; }

    STDMETHODIMP Next(ULONG c, AM_MEDIA_TYPE** types, ULONG* fetched) override
    {
        if (!types) return E_POINTER;
        ULONG n = 0;
        while (n < c && pos_ < formats_.size())
        {
            auto mt = static_cast<AM_MEDIA_TYPE*>(CoTaskMemAlloc(sizeof(AM_MEDIA_TYPE)));
            if (!mt || FAILED(BuildMediaType(formats_[pos_], mt))) { CoTaskMemFree(mt); break; }
            types[n++] = mt;
            pos_++;
        }
        if (fetched) *fetched = n;
        return n == c ? S_OK : S_FALSE;
    }
    STDMETHODIMP Skip(ULONG c) override
    {
        pos_ += c;
        if (pos_ > formats_.size()) { pos_ = formats_.size(); return S_FALSE; }
        return S_OK;
    }
    STDMETHODIMP Reset() override { pos_ = 0; return S_OK; }
    STDMETHODIMP Clone(IEnumMediaTypes** e) override
    {
        if (!e) return E_POINTER;
        *e = new (std::nothrow) TypeEnum(formats_, pos_);
        return *e ? S_OK : E_OUTOFMEMORY;
    }

private:
    std::atomic<long> refs_{1};
    std::vector<VideoFormat> formats_;
    size_t pos_;
};

LPWSTR CoTaskStrDup(const wchar_t* s)
{
    size_t bytes = (wcslen(s) + 1) * sizeof(wchar_t);
    auto p = static_cast<LPWSTR>(CoTaskMemAlloc(bytes));
    if (p) memcpy(p, s, bytes);
    return p;
}

struct Lock
{
    explicit Lock(CRITICAL_SECTION& cs) : cs_(cs) { EnterCriticalSection(&cs_); }
    ~Lock() { LeaveCriticalSection(&cs_); }
    CRITICAL_SECTION& cs_;
};
} // namespace

// ---------------------------------------------------------------------------
// CamPin
// ---------------------------------------------------------------------------

CamPin::CamPin(CamFilter* filter) : filter_(filter) {}

CamPin::~CamPin()
{
    Inactive();
    ReleaseConnection();
}

STDMETHODIMP CamPin::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    if (riid == IID_IUnknown || riid == IID_IPin) *ppv = static_cast<IPin*>(this);
    else if (riid == IID_IAMStreamConfig) *ppv = static_cast<IAMStreamConfig*>(this);
    else if (riid == IID_IKsPropertySet) *ppv = static_cast<IKsPropertySet*>(this);
    else { *ppv = nullptr; return E_NOINTERFACE; }
    AddRef();
    return S_OK;
}

STDMETHODIMP_(ULONG) CamPin::AddRef() { return filter_->AddRef(); }
STDMETHODIMP_(ULONG) CamPin::Release() { return filter_->Release(); }

std::vector<VideoFormat> CamPin::Formats() const
{
    // The size LiveBackdrop is publishing comes first, then common sizes
    // (frames are scaled if an app picks a different one).
    int nw = 1280, nh = 720;
    const_cast<FrameQueue&>(queue_).PeekSize(&nw, &nh);
    std::vector<std::pair<int, int>> sizes = {{nw, nh}};
    for (auto s : {std::make_pair(1280, 720), std::make_pair(1920, 1080), std::make_pair(640, 360), std::make_pair(640, 480)})
        if (std::find(sizes.begin(), sizes.end(), s) == sizes.end()) sizes.push_back(s);

    std::vector<VideoFormat> out;
    if (hasPreferred_) out.push_back(preferred_);
    for (auto f : {PixelFormat::NV12, PixelFormat::YUY2, PixelFormat::I420})
        for (auto& s : sizes)
            out.push_back({f, s.first, s.second, 333333});
    return out;
}

STDMETHODIMP CamPin::Connect(IPin* receiver, const AM_MEDIA_TYPE* pmt)
{
    if (!receiver) return E_POINTER;
    Lock l(filter_->lock);
    if (connected_) return VFW_E_ALREADY_CONNECTED;
    if (filter_->state != State_Stopped) return VFW_E_NOT_STOPPED;

    VideoFormat requested;
    if (pmt && ParseMediaType(pmt, &requested))
    {
        AM_MEDIA_TYPE mt;
        if (FAILED(BuildMediaType(requested, &mt))) return E_OUTOFMEMORY;
        HRESULT hr = TryConnect(receiver, &mt);
        FreeMediaTypeContents(mt);
        return hr;
    }

    for (const auto& f : Formats())
    {
        AM_MEDIA_TYPE mt;
        if (FAILED(BuildMediaType(f, &mt))) return E_OUTOFMEMORY;
        bool partialMatch = !pmt
            || ((pmt->majortype == GUID_NULL || pmt->majortype == mt.majortype)
                && (pmt->subtype == GUID_NULL || pmt->subtype == mt.subtype));
        HRESULT hr = partialMatch ? TryConnect(receiver, &mt) : E_FAIL;
        FreeMediaTypeContents(mt);
        if (SUCCEEDED(hr)) return hr;
    }
    return VFW_E_NO_ACCEPTABLE_TYPES;
}

HRESULT CamPin::TryConnect(IPin* receiver, const AM_MEDIA_TYPE* mt)
{
    VideoFormat vf;
    if (!ParseMediaType(mt, &vf)) return VFW_E_TYPE_NOT_ACCEPTED;
    HRESULT hr = receiver->ReceiveConnection(this, mt);
    if (FAILED(hr)) return hr;

    IMemInputPin* input = nullptr;
    hr = receiver->QueryInterface(IID_IMemInputPin, reinterpret_cast<void**>(&input));
    if (SUCCEEDED(hr)) hr = DecideAllocator(input, ImageSize(vf.format, vf.width, vf.height));
    if (FAILED(hr))
    {
        if (input) input->Release();
        receiver->Disconnect();
        return hr;
    }

    connected_ = receiver;
    connected_->AddRef();
    input_ = input;
    FreeMediaTypeContents(mt_);
    CopyMediaType(&mt_, mt);
    format_ = vf;
    return S_OK;
}

HRESULT CamPin::DecideAllocator(IMemInputPin* input, DWORD sampleSize)
{
    ALLOCATOR_PROPERTIES req = {};
    input->GetAllocatorRequirements(&req);

    auto tryAllocator = [&](IMemAllocator* a) -> HRESULT {
        ALLOCATOR_PROPERTIES want = {};
        want.cBuffers = std::max<long>(req.cBuffers, 3);
        want.cbBuffer = std::max<long>(req.cbBuffer, (long)sampleSize);
        want.cbAlign = std::max<long>(req.cbAlign, 1);
        want.cbPrefix = req.cbPrefix;
        ALLOCATOR_PROPERTIES actual = {};
        HRESULT hr = a->SetProperties(&want, &actual);
        if (FAILED(hr)) return hr;
        if (actual.cbBuffer < (long)sampleSize) return E_FAIL;
        return input->NotifyAllocator(a, FALSE);
    };

    IMemAllocator* a = nullptr;
    if (SUCCEEDED(input->GetAllocator(&a)) && a)
    {
        if (SUCCEEDED(tryAllocator(a))) { allocator_ = a; return S_OK; }
        a->Release();
        a = nullptr;
    }
    HRESULT hr = CoCreateInstance(CLSID_MemoryAllocator, nullptr, CLSCTX_INPROC_SERVER, IID_IMemAllocator, reinterpret_cast<void**>(&a));
    if (FAILED(hr)) return hr;
    hr = tryAllocator(a);
    if (FAILED(hr)) { a->Release(); return hr; }
    allocator_ = a;
    return S_OK;
}

void CamPin::ReleaseConnection()
{
    if (allocator_) { allocator_->Release(); allocator_ = nullptr; }
    if (input_) { input_->Release(); input_ = nullptr; }
    if (connected_) { connected_->Release(); connected_ = nullptr; }
    FreeMediaTypeContents(mt_);
    ZeroMemory(&mt_, sizeof(mt_));
}

STDMETHODIMP CamPin::ReceiveConnection(IPin*, const AM_MEDIA_TYPE*) { return E_UNEXPECTED; } // output pin

STDMETHODIMP CamPin::Disconnect()
{
    Lock l(filter_->lock);
    if (filter_->state != State_Stopped) return VFW_E_NOT_STOPPED;
    if (!connected_) return S_FALSE;
    ReleaseConnection();
    return S_OK;
}

STDMETHODIMP CamPin::ConnectedTo(IPin** pin)
{
    if (!pin) return E_POINTER;
    Lock l(filter_->lock);
    *pin = connected_;
    if (!connected_) return VFW_E_NOT_CONNECTED;
    connected_->AddRef();
    return S_OK;
}

STDMETHODIMP CamPin::ConnectionMediaType(AM_MEDIA_TYPE* pmt)
{
    if (!pmt) return E_POINTER;
    Lock l(filter_->lock);
    if (!connected_) { ZeroMemory(pmt, sizeof(*pmt)); return VFW_E_NOT_CONNECTED; }
    return CopyMediaType(pmt, &mt_);
}

STDMETHODIMP CamPin::QueryPinInfo(PIN_INFO* info)
{
    if (!info) return E_POINTER;
    info->pFilter = filter_;
    filter_->AddRef();
    info->dir = PINDIR_OUTPUT;
    wcscpy_s(info->achName, LBC_PIN_NAME);
    return S_OK;
}

STDMETHODIMP CamPin::QueryDirection(PIN_DIRECTION* dir)
{
    if (!dir) return E_POINTER;
    *dir = PINDIR_OUTPUT;
    return S_OK;
}

STDMETHODIMP CamPin::QueryId(LPWSTR* id)
{
    if (!id) return E_POINTER;
    *id = CoTaskStrDup(LBC_PIN_NAME);
    return *id ? S_OK : E_OUTOFMEMORY;
}

STDMETHODIMP CamPin::QueryAccept(const AM_MEDIA_TYPE* pmt)
{
    VideoFormat vf;
    return ParseMediaType(pmt, &vf) ? S_OK : S_FALSE;
}

STDMETHODIMP CamPin::EnumMediaTypes(IEnumMediaTypes** e)
{
    if (!e) return E_POINTER;
    *e = new (std::nothrow) TypeEnum(Formats());
    return *e ? S_OK : E_OUTOFMEMORY;
}

STDMETHODIMP CamPin::QueryInternalConnections(IPin**, ULONG*) { return E_NOTIMPL; }
STDMETHODIMP CamPin::EndOfStream() { return E_UNEXPECTED; }
STDMETHODIMP CamPin::BeginFlush() { return E_UNEXPECTED; }
STDMETHODIMP CamPin::EndFlush() { return E_UNEXPECTED; }
STDMETHODIMP CamPin::NewSegment(REFERENCE_TIME, REFERENCE_TIME, double) { return S_OK; }

// IAMStreamConfig --------------------------------------------------------

STDMETHODIMP CamPin::SetFormat(AM_MEDIA_TYPE* pmt)
{
    Lock l(filter_->lock);
    if (!pmt) { hasPreferred_ = false; return S_OK; }
    VideoFormat vf;
    if (!ParseMediaType(pmt, &vf)) return VFW_E_INVALIDMEDIATYPE;
    if (filter_->state != State_Stopped) return VFW_E_NOT_STOPPED;
    preferred_ = vf;
    hasPreferred_ = true;
    if (connected_ && filter_->graph)
    {
        bool same = vf.format == format_.format && vf.width == format_.width && vf.height == format_.height;
        if (!same) return filter_->graph->Reconnect(this);
    }
    return S_OK;
}

STDMETHODIMP CamPin::GetFormat(AM_MEDIA_TYPE** ppmt)
{
    if (!ppmt) return E_POINTER;
    Lock l(filter_->lock);
    auto mt = static_cast<AM_MEDIA_TYPE*>(CoTaskMemAlloc(sizeof(AM_MEDIA_TYPE)));
    if (!mt) return E_OUTOFMEMORY;
    HRESULT hr = connected_ ? CopyMediaType(mt, &mt_) : BuildMediaType(Formats().front(), mt);
    if (FAILED(hr)) { CoTaskMemFree(mt); return hr; }
    *ppmt = mt;
    return S_OK;
}

STDMETHODIMP CamPin::GetNumberOfCapabilities(int* count, int* size)
{
    if (!count || !size) return E_POINTER;
    Lock l(filter_->lock);
    bool had = hasPreferred_;
    hasPreferred_ = false; // capabilities list is the fixed set
    *count = (int)Formats().size();
    hasPreferred_ = had;
    *size = sizeof(VIDEO_STREAM_CONFIG_CAPS);
    return S_OK;
}

STDMETHODIMP CamPin::GetStreamCaps(int index, AM_MEDIA_TYPE** ppmt, BYTE* scc)
{
    if (!ppmt || !scc) return E_POINTER;
    Lock l(filter_->lock);
    bool had = hasPreferred_;
    hasPreferred_ = false;
    auto formats = Formats();
    hasPreferred_ = had;
    if (index < 0 || index >= (int)formats.size()) return S_FALSE;
    const auto& f = formats[index];

    auto mt = static_cast<AM_MEDIA_TYPE*>(CoTaskMemAlloc(sizeof(AM_MEDIA_TYPE)));
    if (!mt) return E_OUTOFMEMORY;
    HRESULT hr = BuildMediaType(f, mt);
    if (FAILED(hr)) { CoTaskMemFree(mt); return hr; }
    *ppmt = mt;

    auto caps = reinterpret_cast<VIDEO_STREAM_CONFIG_CAPS*>(scc);
    ZeroMemory(caps, sizeof(*caps));
    caps->guid = FORMAT_VideoInfo;
    caps->InputSize = {f.width, f.height};
    caps->MinCroppingSize = caps->MaxCroppingSize = {f.width, f.height};
    caps->MinOutputSize = caps->MaxOutputSize = {f.width, f.height};
    caps->CropGranularityX = caps->CropGranularityY = 1;
    caps->CropAlignX = caps->CropAlignY = 1;
    caps->OutputGranularityX = caps->OutputGranularityY = 1;
    caps->MinFrameInterval = 333333;   // 30 fps
    caps->MaxFrameInterval = 1000000;  // 10 fps
    LONG bits = (LONG)ImageSize(f.format, f.width, f.height) * 8;
    caps->MinBitsPerSecond = bits * 10;
    caps->MaxBitsPerSecond = bits * 30;
    return S_OK;
}

// IKsPropertySet -----------------------------------------------------------

STDMETHODIMP CamPin::Set(REFGUID, DWORD, LPVOID, DWORD, LPVOID, DWORD) { return E_NOTIMPL; }

STDMETHODIMP CamPin::Get(REFGUID set, DWORD id, LPVOID, DWORD, LPVOID data, DWORD cb, DWORD* returned)
{
    if (set != AMPROPSETID_Pin) return E_PROP_SET_UNSUPPORTED;
    if (id != AMPROPERTY_PIN_CATEGORY) return E_PROP_ID_UNSUPPORTED;
    if (returned) *returned = sizeof(GUID);
    if (!data) return returned ? S_OK : E_POINTER;
    if (cb < sizeof(GUID)) return E_UNEXPECTED;
    *static_cast<GUID*>(data) = PIN_CATEGORY_CAPTURE;
    return S_OK;
}

STDMETHODIMP CamPin::QuerySupported(REFGUID set, DWORD id, DWORD* support)
{
    if (set != AMPROPSETID_Pin) return E_PROP_SET_UNSUPPORTED;
    if (id != AMPROPERTY_PIN_CATEGORY) return E_PROP_ID_UNSUPPORTED;
    if (support) *support = KSPROPERTY_SUPPORT_GET;
    return S_OK;
}

// Streaming ----------------------------------------------------------------

HRESULT CamPin::Active()
{
    if (!connected_ || !allocator_) return S_OK;
    HRESULT hr = allocator_->Commit();
    if (FAILED(hr)) return hr;
    stop_ = false;
    thread_ = CreateThread(nullptr, 0, ThreadProc, this, 0, nullptr);
    return thread_ ? S_OK : HRESULT_FROM_WIN32(GetLastError());
}

HRESULT CamPin::Inactive()
{
    stop_ = true;
    if (allocator_) allocator_->Decommit(); // unblocks GetBuffer
    if (thread_)
    {
        WaitForSingleObject(thread_, INFINITE);
        CloseHandle(thread_);
        thread_ = nullptr;
    }
    return S_OK;
}

DWORD WINAPI CamPin::ThreadProc(LPVOID self)
{
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    static_cast<CamPin*>(self)->StreamThread();
    CoUninitialize();
    return 0;
}

void CamPin::StreamThread()
{
    timeBeginPeriod(1);
    const VideoFormat fmt = format_;
    const REFERENCE_TIME interval = fmt.interval > 0 ? fmt.interval : 333333;
    const DWORD sampleSize = ImageSize(fmt.format, fmt.width, fmt.height);
    std::vector<uint8_t> nv12;
    LARGE_INTEGER freq, t0, now;
    QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&t0);
    int64_t frame = 0;
    bool first = true;

    while (!stop_)
    {
        // Pace to the negotiated frame rate.
        int64_t dueTicks = t0.QuadPart + (int64_t)((double)frame * interval / 1e7 * freq.QuadPart);
        QueryPerformanceCounter(&now);
        if (now.QuadPart < dueTicks)
        {
            DWORD ms = (DWORD)((dueTicks - now.QuadPart) * 1000 / freq.QuadPart);
            Sleep(ms > 0 ? ms : 0);
            continue;
        }
        frame++;
        if ((now.QuadPart - dueTicks) * 10 > freq.QuadPart) { t0 = now; frame = 1; } // fell >100 ms behind: resync

        FILTER_STATE st;
        REFERENCE_TIME tStart;
        IReferenceClock* clock;
        {
            Lock l(filter_->lock);
            st = filter_->state;
            tStart = filter_->startTime;
            clock = filter_->clock;
            if (clock) clock->AddRef();
        }
        if (st != State_Running)
        {
            if (clock) clock->Release();
            first = true;
            continue; // live source: deliver only while running
        }

        IMediaSample* sample = nullptr;
        if (FAILED(allocator_->GetBuffer(&sample, nullptr, nullptr, 0)) || !sample)
        {
            if (clock) clock->Release();
            continue;
        }

        BYTE* dst = nullptr;
        if (SUCCEEDED(sample->GetPointer(&dst)) && sample->GetSize() >= (long)sampleSize)
        {
            int sw = 0, sh = 0;
            if (queue_.ReadLatest(nv12, &sw, &sh)) ConvertFrame(nv12.data(), sw, sh, fmt.format, dst, fmt.width, fmt.height);
            else FillPlaceholder(fmt.format, dst, fmt.width, fmt.height);
            sample->SetActualDataLength(sampleSize);

            REFERENCE_TIME start = 0;
            if (clock && SUCCEEDED(clock->GetTime(&start))) start -= tStart;
            else start = frame * interval;
            REFERENCE_TIME end = start + interval;
            sample->SetTime(&start, &end);
            sample->SetSyncPoint(TRUE);
            sample->SetDiscontinuity(first ? TRUE : FALSE);
            first = false;

            HRESULT hr = input_->Receive(sample);
            if (hr == S_OK) queue_.Heartbeat(); // a meeting app took the frame
            if (hr == S_FALSE || FAILED(hr))
            {
                // Downstream asked us to stop delivering (e.g. flushing or stopping).
                sample->Release();
                if (clock) clock->Release();
                Sleep(10);
                continue;
            }
        }
        sample->Release();
        if (clock) clock->Release();
    }
    timeEndPeriod(1);
}

// ---------------------------------------------------------------------------
// CamFilter
// ---------------------------------------------------------------------------

CamFilter::CamFilter() : pin_(this)
{
    InitializeCriticalSection(&lock);
    wcscpy_s(name_, LBC_FRIENDLY_NAME);
    g_objects++;
}

CamFilter::~CamFilter()
{
    pin_.Inactive();
    if (clock) clock->Release();
    DeleteCriticalSection(&lock);
    g_objects--;
}

STDMETHODIMP CamFilter::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    if (riid == IID_IUnknown || riid == IID_IBaseFilter || riid == IID_IMediaFilter || riid == IID_IPersist)
        *ppv = static_cast<IBaseFilter*>(this);
    else if (riid == IID_IAMFilterMiscFlags)
        *ppv = static_cast<IAMFilterMiscFlags*>(this);
    else if (riid == IID_IAMStreamConfig || riid == IID_IKsPropertySet)
        return pin_.QueryInterface(riid, ppv); // some apps look for these on the filter
    else { *ppv = nullptr; return E_NOINTERFACE; }
    AddRef();
    return S_OK;
}

STDMETHODIMP_(ULONG) CamFilter::AddRef() { return ++refs_; }

STDMETHODIMP_(ULONG) CamFilter::Release()
{
    long r = --refs_;
    if (r == 0) delete this;
    return r;
}

STDMETHODIMP CamFilter::GetClassID(CLSID* id)
{
    if (!id) return E_POINTER;
    *id = CLSID_LiveBackdropCam;
    return S_OK;
}

STDMETHODIMP CamFilter::Stop()
{
    {
        Lock l(lock);
        if (state == State_Stopped) return S_OK;
        state = State_Stopped;
    }
    // Join the streaming thread outside the lock: it takes the lock each frame.
    pin_.Inactive();
    return S_OK;
}

STDMETHODIMP CamFilter::Pause()
{
    Lock l(lock);
    if (state == State_Stopped)
    {
        HRESULT hr = pin_.Active();
        if (FAILED(hr)) return hr;
    }
    state = State_Paused;
    return S_OK;
}

STDMETHODIMP CamFilter::Run(REFERENCE_TIME tStart)
{
    Lock l(lock);
    if (state == State_Stopped)
    {
        HRESULT hr = pin_.Active();
        if (FAILED(hr)) return hr;
    }
    startTime = tStart;
    state = State_Running;
    return S_OK;
}

STDMETHODIMP CamFilter::GetState(DWORD, FILTER_STATE* s)
{
    if (!s) return E_POINTER;
    Lock l(lock);
    *s = state;
    return state == State_Paused ? VFW_S_CANT_CUE : S_OK; // live source
}

STDMETHODIMP CamFilter::SetSyncSource(IReferenceClock* c)
{
    Lock l(lock);
    if (c) c->AddRef();
    if (clock) clock->Release();
    clock = c;
    return S_OK;
}

STDMETHODIMP CamFilter::GetSyncSource(IReferenceClock** c)
{
    if (!c) return E_POINTER;
    Lock l(lock);
    *c = clock;
    if (clock) clock->AddRef();
    return S_OK;
}

STDMETHODIMP CamFilter::EnumPins(IEnumPins** e)
{
    if (!e) return E_POINTER;
    *e = new (std::nothrow) PinEnum(&pin_);
    return *e ? S_OK : E_OUTOFMEMORY;
}

STDMETHODIMP CamFilter::FindPin(LPCWSTR id, IPin** pin)
{
    if (!id || !pin) return E_POINTER;
    if (_wcsicmp(id, LBC_PIN_NAME) != 0) { *pin = nullptr; return VFW_E_NOT_FOUND; }
    *pin = &pin_;
    pin_.AddRef();
    return S_OK;
}

STDMETHODIMP CamFilter::QueryFilterInfo(FILTER_INFO* info)
{
    if (!info) return E_POINTER;
    Lock l(lock);
    wcscpy_s(info->achName, name_);
    info->pGraph = graph;
    if (graph) graph->AddRef();
    return S_OK;
}

STDMETHODIMP CamFilter::JoinFilterGraph(IFilterGraph* g, LPCWSTR name)
{
    Lock l(lock);
    graph = g;
    if (name) wcsncpy_s(name_, name, _TRUNCATE);
    return S_OK;
}

STDMETHODIMP CamFilter::QueryVendorInfo(LPWSTR* info)
{
    if (!info) return E_POINTER;
    *info = CoTaskStrDup(L"LiveBackdrop");
    return *info ? S_OK : E_OUTOFMEMORY;
}

STDMETHODIMP_(ULONG) CamFilter::GetMiscFlags() { return AM_FILTER_MISC_FLAGS_IS_SOURCE; }
