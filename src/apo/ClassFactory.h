// Fabrique COM de l'objet APO (CLSID_OpticalVolumeApo uniquement).
#pragma once

#include <windows.h>
#include <unknwn.h>
#include <atomic>

namespace ov {

class ClassFactory final : public IClassFactory
{
public:
    ClassFactory();

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // IClassFactory
    STDMETHODIMP CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) override;
    STDMETHODIMP LockServer(BOOL fLock) override;

private:
    ~ClassFactory();
    ClassFactory(const ClassFactory&) = delete;
    ClassFactory& operator=(const ClassFactory&) = delete;

    std::atomic<ULONG> m_ref{ 1 };
};

} // namespace ov
