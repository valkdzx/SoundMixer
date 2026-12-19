
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <audioenginebaseapo.h>
#include <audiomediatype.h>
#include <mmdeviceapi.h>
#include <propsys.h>
#include <wchar.h>
#include <sddl.h>
#include <new>
#include <math.h>
#include <stdio.h>
#include <stdarg.h>
#include "SharedLayout.h"

static void DiagLog(const char* fmt, ...)
{
    char msg[512];
    va_list ap;
    va_start(ap, fmt);
    int n = _vsnprintf_s(msg, sizeof(msg), _TRUNCATE, fmt, ap);
    va_end(ap);
    if (n < 0) n = (int)strlen(msg);
    char line[600];
    SYSTEMTIME t;
    GetLocalTime(&t);
    int len = sprintf_s(line, "%02d:%02d:%02d.%03d [pid %lu] %s\r\n", t.wHour, t.wMinute, t.wSecond,
                        t.wMilliseconds, GetCurrentProcessId(), msg);
    if (HANDLE ev = RegisterEventSourceW(nullptr, L"SoundMixerAPO")) {
        wchar_t wmsg[512];
        MultiByteToWideChar(CP_ACP, 0, msg, -1, wmsg, 512);
        LPCWSTR strs[1] = {wmsg};
        ReportEventW(ev, EVENTLOG_INFORMATION_TYPE, 0, 1000, nullptr, 1, 0, strs, nullptr);
        DeregisterEventSource(ev);
    }
    wchar_t paths[2][MAX_PATH] = {};
    DWORD tl = GetTempPathW(MAX_PATH, paths[0]);
    if (tl && tl < MAX_PATH - 32) wcscat_s(paths[0], L"SoundMixerAPO.log");
    else paths[0][0] = 0;
    ExpandEnvironmentStringsW(L"%ProgramData%\\SoundMixer\\apo.log", paths[1], MAX_PATH);
    for (auto& path : paths) {
        if (!path[0]) continue;
        HANDLE f = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                               OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (f == INVALID_HANDLE_VALUE) continue;
        DWORD w;
        WriteFile(f, line, (DWORD)len, &w, nullptr);
        CloseHandle(f);
    }
}

static const CLSID CLSID_SoundMixerAPO =
    {0x6e3b1c42, 0x8f7a, 0x4d2b, {0x9c, 0x51, 0x3a, 0x7e, 0x0f, 0x4d, 0x8b, 0x21}};
static const GUID kFloatSubtype =
    {0x00000003, 0x0000, 0x0010, {0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71}};

static HMODULE g_module = nullptr;
static volatile LONG g_objects = 0;
static volatile LONG g_locks = 0;

struct SharedSlot {
    wchar_t key[MSB_KEY_LEN];
    HANDLE mapping;
    MsbShared* shared;
};
static SharedSlot g_slots[32];
static SRWLOCK g_sharedLock = SRWLOCK_INIT;

static HANDLE CreateSection(const wchar_t* key)
{
    PSECURITY_DESCRIPTOR sd = nullptr;
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
            L"D:P(A;;GA;;;SY)(A;;GA;;;LS)(A;;GA;;;BA)(A;;GRGW;;;IU)S:(ML;;NW;;;ME)",
            SDDL_REVISION_1, &sd, nullptr)) {
        DiagLog("shared: SDDL failed, error %lu", GetLastError());
        return nullptr;
    }
    wchar_t name[160];
    swprintf_s(name, L"%s%s", MSB_SECTION_PREFIX, key);
    SECURITY_ATTRIBUTES sa = {sizeof(sa), sd, FALSE};
    HANDLE h = CreateFileMappingW(INVALID_HANDLE_VALUE, &sa, PAGE_READWRITE | SEC_COMMIT,
                                  0, (DWORD)MSB_TOTAL_SIZE, name);
    DWORD err = GetLastError();
    LocalFree(sd);
    if (!h) DiagLog("shared[%ls]: section create failed, error %lu", key, err);
    else DiagLog("shared[%ls]: section %s", key, err == ERROR_ALREADY_EXISTS ? "opened" : "created");
    return h;
}

static HANDLE OpenFileSection(const wchar_t* key)
{
    wchar_t tmpl[MAX_PATH], path[MAX_PATH];
    swprintf_s(tmpl, L"%sshm_%s.bin", MSB_SHARED_DIR, key);
    if (!ExpandEnvironmentStringsW(tmpl, path, MAX_PATH)) return nullptr;
    HANDLE f = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) {
        DiagLog("shared[%ls]: CreateFile failed, error %lu", key, GetLastError());
        return nullptr;
    }
    HANDLE h = nullptr;
    LARGE_INTEGER sz;
    if (GetFileSizeEx(f, &sz) && (size_t)sz.QuadPart >= MSB_TOTAL_SIZE)
        h = CreateFileMappingW(f, nullptr, PAGE_READWRITE, 0, 0, nullptr);
    if (!h) DiagLog("shared[%ls]: mapping failed, error %lu", key, GetLastError());
    CloseHandle(f);
    return h;
}

static MsbShared* AcquireShared(const wchar_t* key)
{
    MsbShared* result = nullptr;
    AcquireSRWLockExclusive(&g_sharedLock);
    SharedSlot* free = nullptr;
    for (auto& slot : g_slots) {
        if (slot.shared && _wcsicmp(slot.key, key) == 0) {
            result = slot.shared;
            break;
        }
        if (!slot.shared && !free) free = &slot;
    }
    if (!result && free) {
        HANDLE h = CreateSection(key);
        if (!h) h = OpenFileSection(key);
        if (h) {
            void* p = MapViewOfFile(h, FILE_MAP_ALL_ACCESS, 0, 0, MSB_TOTAL_SIZE);
            if (p) {
                auto* s = static_cast<MsbShared*>(p);
                if (s->magic != MSB_MAGIC || s->version != MSB_VERSION ||
                    s->capacity == 0 || s->capacity > MSB_CAPACITY) {
                    s->magic = 0;
                    MemoryBarrier();
                    s->version = MSB_VERSION;
                    s->capacity = MSB_CAPACITY;
                    s->written = 0;
                    s->total = 0;
                    s->volume = 1.0f;
                    MemoryBarrier();
                    s->magic = MSB_MAGIC;
                }
                wcscpy_s(free->key, key);
                free->mapping = h;
                free->shared = s;
                result = s;
                DiagLog("shared[%ls]: mapped OK", key);
            } else {
                CloseHandle(h);
            }
        }
    }
    ReleaseSRWLockExclusive(&g_sharedLock);
    return result;
}

static void ReleaseSharedAll()
{
    for (auto& slot : g_slots) {
        if (slot.shared) UnmapViewOfFile(slot.shared);
        if (slot.mapping) CloseHandle(slot.mapping);
        slot = {};
    }
}

static void NormalizeKey(const wchar_t* id, wchar_t* key)
{
    const wchar_t* dot = wcsrchr(id, L'.');
    const wchar_t* p = dot ? dot + 1 : id;
    size_t n = 0;
    for (; *p && n + 1 < MSB_KEY_LEN; ++p) {
        if (*p == L'{' || *p == L'}') continue;
        key[n++] = towlower(*p);
    }
    key[n] = 0;
}

static const PROPERTYKEY kEndpointGuid =
    {{0x1da5d803, 0xd492, 0x4edd, {0x8c, 0x23, 0xe0, 0xc0, 0xff, 0xee, 0x7f, 0x0e}}, 4};

static void EndpointKeyFromInit(UINT32 cb, BYTE* data, wchar_t* key)
{
    key[0] = 0;
    if (!data || cb < sizeof(APOInitSystemEffects)) return;
    auto* init = reinterpret_cast<APOInitSystemEffects*>(data);
    __try {
        if (IMMDeviceCollection* col = init->pDeviceCollection) {
            UINT count = 0;
            IMMDevice* dev = nullptr;
            if (SUCCEEDED(col->GetCount(&count)) && count > 0 && SUCCEEDED(col->Item(count - 1, &dev)) && dev) {
                LPWSTR id = nullptr;
                if (SUCCEEDED(dev->GetId(&id)) && id) {
                    NormalizeKey(id, key);
                    CoTaskMemFree(id);
                }
                dev->Release();
            }
        }
        if (!key[0] && init->pAPOEndpointProperties) {
            PROPVARIANT v;
            PropVariantInit(&v);
            if (SUCCEEDED(init->pAPOEndpointProperties->GetValue(kEndpointGuid, &v)) && v.vt == VT_LPWSTR && v.pwszVal)
                NormalizeKey(v.pwszVal, key);
            PropVariantClear(&v);
        }
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        key[0] = 0;
    }
}

class SoundMixerAPO : public IAudioProcessingObject,
                        public IAudioProcessingObjectRT,
                        public IAudioProcessingObjectConfiguration,
                        public IAudioSystemEffects
{
public:
    explicit SoundMixerAPO(IUnknown* outer) : m_inner(this)
    {
        m_outer = outer ? outer : static_cast<IUnknown*>(&m_inner);
        InterlockedIncrement(&g_objects);
        DiagLog("APO created (aggregated=%d)", outer != nullptr);
    }
    virtual ~SoundMixerAPO() { InterlockedDecrement(&g_objects); }

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override { return m_outer->QueryInterface(riid, ppv); }
    STDMETHODIMP_(ULONG) AddRef() override { return m_outer->AddRef(); }
    STDMETHODIMP_(ULONG) Release() override { return m_outer->Release(); }

    HRESULT NDQueryInterface(REFIID riid, void** ppv)
    {
        if (!ppv) return E_POINTER;
        if (riid == __uuidof(IUnknown)) {
            *ppv = static_cast<IUnknown*>(&m_inner);
            m_inner.AddRef();
            return S_OK;
        }
        if (riid == __uuidof(IAudioProcessingObject))
            *ppv = static_cast<IAudioProcessingObject*>(this);
        else if (riid == __uuidof(IAudioProcessingObjectRT))
            *ppv = static_cast<IAudioProcessingObjectRT*>(this);
        else if (riid == __uuidof(IAudioProcessingObjectConfiguration))
            *ppv = static_cast<IAudioProcessingObjectConfiguration*>(this);
        else if (riid == __uuidof(IAudioSystemEffects))
            *ppv = static_cast<IAudioSystemEffects*>(this);
        else {
            *ppv = nullptr;
            return E_NOINTERFACE;
        }
        static_cast<IUnknown*>(*ppv)->AddRef();
        return S_OK;
    }
    ULONG NDAddRef() { return InterlockedIncrement(&m_ref); }
    ULONG NDRelease()
    {
        LONG r = InterlockedDecrement(&m_ref);
        if (r == 0) delete this;
        return r;
    }

    struct Inner : IUnknown {
        SoundMixerAPO* self;
        explicit Inner(SoundMixerAPO* s) : self(s) {}
        STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override { return self->NDQueryInterface(riid, ppv); }
        STDMETHODIMP_(ULONG) AddRef() override { return self->NDAddRef(); }
        STDMETHODIMP_(ULONG) Release() override { return self->NDRelease(); }
    };
    Inner m_inner;

    STDMETHODIMP Reset() override { return S_OK; }
    STDMETHODIMP GetLatency(HNSTIME* t) override
    {
        if (!t) return E_POINTER;
        *t = 0;
        return S_OK;
    }
    STDMETHODIMP GetRegistrationProperties(APO_REG_PROPERTIES** pp) override
    {
        if (!pp) return E_POINTER;
        auto* p = static_cast<APO_REG_PROPERTIES*>(CoTaskMemAlloc(sizeof(APO_REG_PROPERTIES)));
        if (!p) return E_OUTOFMEMORY;
        ZeroMemory(p, sizeof(*p));
        p->clsid = CLSID_SoundMixerAPO;
        p->Flags = static_cast<APO_FLAG>(APO_FLAG_SAMPLESPERFRAME_MUST_MATCH |
                                         APO_FLAG_FRAMESPERSECOND_MUST_MATCH |
                                         APO_FLAG_BITSPERSAMPLE_MUST_MATCH);
        wcscpy_s(p->szFriendlyName, L"SoundMixer APO");
        wcscpy_s(p->szCopyrightInfo, L"Copyright (C) 2026 valkdz");
        p->u32MajorVersion = 1;
        p->u32MinorVersion = 0;
        p->u32MinInputConnections = 1;
        p->u32MaxInputConnections = 1;
        p->u32MinOutputConnections = 1;
        p->u32MaxOutputConnections = 1;
        p->u32MaxInstances = 0xffffffff;
        p->u32NumAPOInterfaces = 1;
        p->iidAPOInterfaceList[0] = __uuidof(IAudioProcessingObject);
        *pp = p;
        return S_OK;
    }
    STDMETHODIMP Initialize(UINT32 cb, BYTE* data) override
    {
        EndpointKeyFromInit(cb, data, m_key);
        if (!m_key[0]) wcscpy_s(m_key, L"default");
        DiagLog("Initialize cb=%u endpoint=%ls", cb, m_key);
        return S_OK;
    }

    STDMETHODIMP IsInputFormatSupported(IAudioMediaType* opposite, IAudioMediaType* requested,
                                        IAudioMediaType** supported) override
    {
        return CheckFormat(opposite, requested, supported);
    }
    STDMETHODIMP IsOutputFormatSupported(IAudioMediaType* opposite, IAudioMediaType* requested,
                                         IAudioMediaType** supported) override
    {
        return CheckFormat(opposite, requested, supported);
    }
    STDMETHODIMP GetInputChannelCount(UINT32* n) override
    {
        if (!n) return E_POINTER;
        *n = m_channels;
        return S_OK;
    }

    STDMETHODIMP LockForProcess(UINT32 nIn, APO_CONNECTION_DESCRIPTOR** in,
                                UINT32 nOut, APO_CONNECTION_DESCRIPTOR** out) override
    {
        if (nIn != 1 || nOut != 1 || !in || !out || !in[0] || !in[0]->pFormat)
            return E_INVALIDARG;
        UNCOMPRESSEDAUDIOFORMAT f;
        HRESULT hr = in[0]->pFormat->GetUncompressedAudioFormat(&f);
        if (FAILED(hr)) return hr;
        DiagLog("LockForProcess: float=%d bytes=%lu ch=%lu rate=%.0f", f.guidFormatType == kFloatSubtype,
                f.dwBytesPerSampleContainer, f.dwSamplesPerFrame, f.fFramesPerSecond);
        if (f.guidFormatType != kFloatSubtype || f.dwBytesPerSampleContainer != 4)
            return APOERR_FORMAT_NOT_SUPPORTED;
        m_channels = f.dwSamplesPerFrame ? f.dwSamplesPerFrame : 1;
        m_rate = f.fFramesPerSecond > 0 ? f.fFramesPerSecond : 48000.0f;
        m_shared = AcquireShared(m_key);
        m_clipId = m_shared ? m_shared->clipId : 0;
        if (m_shared) m_shared->apoRate = (uint32_t)m_rate;
        m_cursor = -1.0;
        m_hbFrames = 0;
        m_hbEvery = (UINT32)(m_rate / 4);
        m_locked = true;
        return S_OK;
    }
    STDMETHODIMP UnlockForProcess() override
    {
        m_locked = false;
        return S_OK;
    }

    STDMETHODIMP_(void) APOProcess(UINT32 nIn, APO_CONNECTION_PROPERTY** in,
                                   UINT32 nOut, APO_CONNECTION_PROPERTY** out) override
    {
        if (nIn < 1 || nOut < 1) return;
        APO_CONNECTION_PROPERTY* pi = in[0];
        APO_CONNECTION_PROPERTY* po = out[0];
        const UINT32 frames = pi->u32ValidFrameCount;
        const UINT32 ch = m_channels;
        float* src = reinterpret_cast<float*>(pi->pBuffer);
        float* dst = reinterpret_cast<float*>(po->pBuffer);
        const bool silentIn = pi->u32BufferFlags == BUFFER_SILENT;

        if (silentIn)
            ZeroMemory(dst, (size_t)frames * ch * sizeof(float));
        else if (dst != src)
            CopyMemory(dst, src, (size_t)frames * ch * sizeof(float));

        bool mixed = Mix(dst, frames, ch);

        po->u32ValidFrameCount = frames;
        (void)mixed;
        po->u32BufferFlags = BUFFER_VALID;
    }
    STDMETHODIMP_(UINT32) CalcInputFrames(UINT32 n) override { return n; }
    STDMETHODIMP_(UINT32) CalcOutputFrames(UINT32 n) override { return n; }

private:
    HRESULT CheckFormat(IAudioMediaType* opposite, IAudioMediaType* requested,
                        IAudioMediaType** supported)
    {
        if (!requested || !supported) return E_POINTER;
        *supported = nullptr;
        UNCOMPRESSEDAUDIOFORMAT f;
        HRESULT hr = requested->GetUncompressedAudioFormat(&f);
        if (FAILED(hr)) return hr;
        if (f.guidFormatType != kFloatSubtype || f.dwBytesPerSampleContainer != 4)
            return APOERR_FORMAT_NOT_SUPPORTED;
        if (opposite) {
            UNCOMPRESSEDAUDIOFORMAT o;
            if (SUCCEEDED(opposite->GetUncompressedAudioFormat(&o)) &&
                (o.dwSamplesPerFrame != f.dwSamplesPerFrame || o.fFramesPerSecond != f.fFramesPerSecond ||
                 o.guidFormatType != f.guidFormatType || o.dwBytesPerSampleContainer != 4)) {
                if (o.guidFormatType == kFloatSubtype && o.dwBytesPerSampleContainer == 4) {
                    opposite->AddRef();
                    *supported = opposite;
                    return S_FALSE;
                }
                return APOERR_FORMAT_NOT_SUPPORTED;
            }
        }
        requested->AddRef();
        *supported = requested;
        return S_OK;
    }

    bool Mix(float* dst, UINT32 frames, UINT32 ch)
    {
        MsbShared* s = m_shared;
        if (!s || s->magic != MSB_MAGIC) return false;
        m_hbFrames += frames;
        if (m_hbFrames >= m_hbEvery) {
            m_hbFrames = 0;
            s->heartbeat = s->heartbeat + 1;
        }

        const int64_t id = s->clipId;
        if (id != m_clipId) {
            m_clipId = id;
            m_cursor = 0.0;
        }
        MemoryBarrier();
        const int64_t total = s->total;
        if (total <= 0) return false;
        const int64_t written = s->written;
        const float vol = s->volume;
        const int64_t cap = s->capacity;
        if (cap > MSB_CAPACITY) return false;
        if (written <= 0 || cap <= 0) return false;
        if (m_cursor < 0.0) {
            int64_t p = s->playhead;
            if (p < written - cap) p = written - cap;
            if (p < 0) p = 0;
            m_cursor = (double)p;
        }
        if (m_cursor >= (double)total) return false;

        const double step = (double)MSB_CLIP_RATE / m_rate;
        const float* data = s->data;
        bool mixed = false;
        for (UINT32 f = 0; f < frames; ++f) {
            if (m_cursor >= (double)total) break;
            int64_t k = (int64_t)m_cursor;
            if (k >= written) break;
            if (k < written - cap) {
                m_cursor = (double)(written - cap);
                k = (int64_t)m_cursor;
            }
            const float frac = (float)(m_cursor - (double)k);
            const int64_t k2 = (k + 1 < written) ? k + 1 : k;
            const float* a = data + (k % cap) * 2;
            const float* b = data + (k2 % cap) * 2;
            float l = (a[0] + (b[0] - a[0]) * frac) * vol;
            float r = (a[1] + (b[1] - a[1]) * frac) * vol;
            float* o = dst + (size_t)f * ch;
            if (ch == 1) {
                o[0] = Clamp(o[0] + 0.5f * (l + r));
            } else {
                o[0] = Clamp(o[0] + l);
                o[1] = Clamp(o[1] + r);
            }
            m_cursor += step;
            mixed = true;
        }
        return mixed;
    }
    static float Clamp(float v) { return v > 1.0f ? 1.0f : (v < -1.0f ? -1.0f : v); }

    volatile LONG m_ref = 1;
    IUnknown* m_outer = nullptr;
    UINT32 m_channels = 2;
    float m_rate = 48000.0f;
    bool m_locked = false;
    UINT32 m_hbFrames = 0;
    UINT32 m_hbEvery = 12000;
    MsbShared* m_shared = nullptr;
    wchar_t m_key[MSB_KEY_LEN] = L"default";
    int64_t m_clipId = 0;
    double m_cursor = -1.0;
};

class ClassFactory : public IClassFactory
{
public:
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == __uuidof(IUnknown) || riid == __uuidof(IClassFactory)) {
            *ppv = static_cast<IClassFactory*>(this);
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return 2; }
    STDMETHODIMP_(ULONG) Release() override { return 1; }
    STDMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (outer && riid != __uuidof(IUnknown)) return CLASS_E_NOAGGREGATION;
        auto* apo = new (std::nothrow) SoundMixerAPO(outer);
        if (!apo) return E_OUTOFMEMORY;
        HRESULT hr = apo->m_inner.QueryInterface(riid, ppv);
        apo->m_inner.Release();
        return hr;
    }
    STDMETHODIMP LockServer(BOOL lock) override
    {
        if (lock) InterlockedIncrement(&g_locks);
        else InterlockedDecrement(&g_locks);
        return S_OK;
    }
};
static ClassFactory g_factory;

extern "C" BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, LPVOID reserved)
{
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = h;
        DisableThreadLibraryCalls(h);
    } else if (reason == DLL_PROCESS_DETACH && !reserved) {
        ReleaseSharedAll();
    }
    return TRUE;
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID riid, LPVOID* ppv)
{
    if (clsid != CLSID_SoundMixerAPO) return CLASS_E_CLASSNOTAVAILABLE;
    return g_factory.QueryInterface(riid, ppv);
}

STDAPI DllCanUnloadNow()
{
    return (g_objects == 0 && g_locks == 0) ? S_OK : S_FALSE;
}
