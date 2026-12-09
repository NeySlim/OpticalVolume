// Sorties de rendu vues par le moteur (DESIGN.md 9.4) : état MMDevAPI et noms du registre.
// En simulation, les sorties fictives créées par les tests dans l'arbre simulé s'ajoutent aux
// vraies, avec l'état DeviceState de leur clé simulée.
using System;
using System.Collections.Generic;

namespace OpticalVolume
{
    sealed class SortieVue
    {
        public string Guid;               // en minuscules
        public int State;                 // DEVICE_STATE_*, 0 si inconnu
        public SortieNoms Noms;

        public bool Active { get { return State == CoreAudio.DEVICE_STATE_ACTIVE; } }
    }

    static class Endpoints
    {
        public static List<SortieVue> Load(OvContext ctx)
        {
            List<SortieVue> list = new List<SortieVue>();
            List<string> seen = new List<string>();
            bool coreAudioOk = false;
            try
            {
                foreach (CoreAudioDevice d in CoreAudio.EnumerateRender(CoreAudio.DEVICE_STATEMASK_ALL, false))
                {
                    string guid = FxEmplacements.GuidOfId(d.Id);
                    if (guid == null || !FxEmplacements.IsValidGuid(guid) || seen.Contains(guid)) continue;
                    seen.Add(guid);
                    list.Add(Make(ctx, guid, d.State));
                }
                coreAudioOk = true;
            }
            catch (Exception ex)
            {
                Journal.Write("énumération MMDevAPI impossible (" + ex.Message + ") : états lus dans le registre");
            }
            foreach (string guid in ctx.RenderGuids())
            {
                if (seen.Contains(guid)) continue;
                // MMDevAPI a répondu : une sortie réelle qu'il ne liste pas est ignorée. Une sortie
                // fictive de la simulation prend l'état de sa clé simulée.
                if (coreAudioOk && !ctx.IsSimulationOnlyEndpoint(guid)) continue;
                seen.Add(guid);
                int state = ctx.ReadDeviceStateFromRegistry(guid);
                list.Add(Make(ctx, guid, state < 0 ? 0 : state));
            }
            return list;
        }

        static SortieVue Make(OvContext ctx, string guid, int state)
        {
            SortieVue s = new SortieVue();
            s.Guid = guid;
            s.State = state;
            s.Noms = FxEmplacements.LireNoms(ctx, guid);
            return s;
        }
    }
}
