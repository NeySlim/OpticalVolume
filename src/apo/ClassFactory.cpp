#include "ClassFactory.h"

#include "OpticalVolumeApo.h"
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
    if (!ppv) return E_POINTER;
    if (riid == __uuidof(IUnknown) || riid == __uuidof(IClassFactory))
    {
        *ppv = static_cast<IClassFactory*>(this);
        AddRef();
        return S_OK;
    }
    *ppv = nullptr;
    return E_NOINTERFACE;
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
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (pUnkOuter) return CLASS_E_NOAGGREGATION; // agrégation refusée (section 12.4)
    return OpticalVolumeApo::Create(riid, ppv);
}

STDMETHODIMP ClassFactory::LockServer(BOOL fLock)
{
    if (fLock)
        g_lockCount.fetch_add(1);
    else
        g_lockCount.fetch_sub(1);
    return S_OK;
}

} // namespace ov
