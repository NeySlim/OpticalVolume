#include "ClassFactory.h"

#include "OpticalVolumeApo.h"
#include "Trace.h"
#include "VolumeShared.h"

namespace ov {

ClassFactory::ClassFactory()
{
    g_objectCount.fetch_add(1);
}

ClassFactory::~ClassFactory()
{
    g_objectCount.fetch_sub(1);
}

STDMETHODIMP ClassFactory::QueryInterface(REFIID riid, void** ppv)
{
    HRESULT hr = S_OK;
    if (!ppv)
    {
        hr = E_POINTER;
    }
    else if (riid == __uuidof(IUnknown) || riid == __uuidof(IClassFactory))
    {
        *ppv = static_cast<IClassFactory*>(this);
        AddRef();
    }
    else
    {
        *ppv = nullptr;
        hr = E_NOINTERFACE;
    }
    if (trace::Enabled())
    {
        wchar_t iid[64] = {};
        trace::DescribeIid(riid, iid, ARRAYSIZE(iid));
        trace::LineHr(hr, L"fabrique : QueryInterface(%s)%s", iid, FAILED(hr) ? L" REFUSÉE" : L"");
    }
    return hr;
}

STDMETHODIMP_(ULONG) ClassFactory::AddRef()
{
    return m_ref.fetch_add(1) + 1;
}

STDMETHODIMP_(ULONG) ClassFactory::Release()
{
    const ULONG count = m_ref.fetch_sub(1) - 1;
    if (count == 0) delete this;
    return count;
}

STDMETHODIMP ClassFactory::CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv)
{
    HRESULT hr = S_OK;
    if (!ppv)
    {
        hr = E_POINTER;
    }
    else
    {
        *ppv = nullptr;
        // Agrégation acceptée (audiodg crée l'APO agrégé avec IID_IUnknown) ; règle COM :
        // en agrégation, toute autre interface que IID_IUnknown est refusée.
        if (pUnkOuter && riid != __uuidof(IUnknown)) hr = CLASS_E_NOAGGREGATION;
        else hr = OpticalVolumeApo::Create(pUnkOuter, riid, ppv);
    }
    if (trace::Enabled())
    {
        wchar_t iid[64] = {};
        trace::DescribeIid(riid, iid, ARRAYSIZE(iid));
        trace::LineHr(hr, L"fabrique : CreateInstance(externe %s, IID %s)", pUnkOuter ? L"non nul" : L"nul", iid);
    }
    return hr;
}

STDMETHODIMP ClassFactory::LockServer(BOOL fLock)
{
    if (fLock)
        g_lockCount.fetch_add(1);
    else
        g_lockCount.fetch_sub(1);
    trace::Line(L"fabrique : LockServer(%s)", fLock ? L"TRUE" : L"FALSE");
    return S_OK;
}

} // namespace ov
