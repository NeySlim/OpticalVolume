// Seule unité de compilation avec <initguid.h> : elle définit les GUID et clés de
// propriété déclarées par les en-têtes du SDK (notamment PKEY_AudioEndpoint_GUID).
// Les IID d'interfaces sont obtenus par __uuidof et n'ont pas besoin d'être définis ici.

#include <windows.h>
#include <initguid.h>
#include <mmdeviceapi.h>
