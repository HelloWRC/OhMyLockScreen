#include <windows.h>
#include <roerrorapi.h>
#include <algorithm>

namespace
{
    DWORD owner;
    UINT32 previousFlags;
    void* registration;
    HRESULT lastError;
    void* frames[64];
    USHORT observedCount;
    bool capturing;

    LONG CALLBACK Observe(EXCEPTION_POINTERS* exception)
    {
        const auto& record = *exception->ExceptionRecord;
        if (GetCurrentThreadId() != owner || capturing)
            return EXCEPTION_CONTINUE_SEARCH;

        if (record.ExceptionCode == EXCEPTION_RO_ORIGINATEERROR && record.NumberParameters >= 1)
            lastError = static_cast<HRESULT>(record.ExceptionInformation[0]);
        else if (record.ExceptionCode == EXCEPTION_RO_TRANSFORMERROR && record.NumberParameters >= 2)
            lastError = static_cast<HRESULT>(record.ExceptionInformation[1]);
        else
            return EXCEPTION_CONTINUE_SEARCH;

        // Never call managed code, allocate, or handle the exception here.
        capturing = true;
        observedCount = CaptureStackBackTrace(1, ARRAYSIZE(frames), frames, nullptr);
        capturing = false;
        return EXCEPTION_CONTINUE_SEARCH;
    }
}

extern "C" __declspec(dllexport) HRESULT StartObservation()
{
    HRESULT hr = RoGetErrorReportingFlags(&previousFlags);
    if (FAILED(hr))
        return hr;

    owner = GetCurrentThreadId();
    registration = AddVectoredExceptionHandler(1, Observe);
    if (!registration)
        return E_FAIL;

    hr = RoSetErrorReportingFlags(previousFlags | RO_ERROR_REPORTING_FORCEEXCEPTIONS);
    if (FAILED(hr))
        RemoveVectoredExceptionHandler(registration);
    return hr;
}

extern "C" __declspec(dllexport) UINT TakeObservation(HRESULT* error, void** buffer, UINT capacity)
{
    if (GetCurrentThreadId() != owner)
        return 0;

    *error = lastError;
    const UINT size = (std::min<UINT>)(observedCount, capacity);
    for (UINT i = 0; i < size; ++i)
        buffer[i] = frames[i];

    observedCount = 0;
    lastError = S_OK;
    return size;
}

extern "C" __declspec(dllexport) void StopObservation()
{
    RoSetErrorReportingFlags(previousFlags);
    RemoveVectoredExceptionHandler(registration);
}
