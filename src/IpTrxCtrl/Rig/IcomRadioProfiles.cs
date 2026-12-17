// Profili LAN delle radio Icom (dalla 0.5.0) per il collegamento diretto del client alla radio.
// I dati vengono da fonti pubbliche, verificate una per una:
//  - Hamlib (LGPL 2.1+): rigs/icom/icom.c (indirizzi CI-V), include/hamlib/riglist.h (numeri dei modelli),
//    rigs/icom/ic*net.c e rigs/icom/ICOM.md (modelli «Network» 3095-3100, codec e frequenze di campionamento,
//    pacchetti audio da 1364 byte, combinazioni codec/frequenza che la radio accetta ma non trasmette);
//  - IC7760 Control (zl1kfm-ham, GPL 3): ic9700ctl/models.py (scopio, potenze, ingressi di modulazione);
//  - IC7300MK2 LAN Splitter (s53zo, AGPL 3): formato audio LPCM 16 bit 48 kHz dell'IC-7300MK2;
//  - icom-remote-cli (DG7NDV, MIT) e MSHV-IC8TEM (icomlan.cpp): sequenza dell'accesso e scelta dei 48 kHz.
// Qui ci sono solo dati di fatto (numeri e nomi), non codice copiato.

using System;
using System.Collections.Generic;
using System.Linq;

namespace IpTrxCtrl.Rig
{
    /// <summary>Come si collega in rete una radio Icom e cosa offre.</summary>
    public sealed record IcomRadioProfile(
        string Key,              // «IC-9700»: nome mostrato e nome con cui la radio si presenta in rete
        byte CivAddr,            // indirizzo CI-V di fabbrica (è anche quello annunciato nel pacchetto delle capacità)
        int HamlibModel,         // modello Hamlib per il CI-V (rigctld collegato al ponte TCP locale)
        int HamlibNetModel,      // modello Hamlib «Network» (Hamlib 5): solo come riferimento nei registri
        int ScopeAmpMax,         // valore massimo dei livelli dello scopio (27 00; Hamlib data_level_max); 0 = niente panadapter
        int MaxWatts,            // potenza massima (per lo slider in watt)
        string Bands,            // «HF+50», «VHF/UHF»…
        bool Wireless)           // collegamento anche via Wi-Fi (IC-705)
    {
        /// <summary>Frequenza di campionamento chiesta alla radio: 48 kHz, la stessa di RS-BA1, wfview, Hamlib e MSHV.
        /// È l'unica implementata dall'IC-7300MK2 nei programmi provati e la predefinita di Hamlib per tutti i modelli.
        /// Il programma lavora a 8 kHz: si ricampiona 6:1 in ricezione e 1:6 in trasmissione.</summary>
        public int PreferredRate => 48000;

        /// <summary>Kenwood con KNS (Kenwood Network Command System): CAT su TCP, audio RTP su UDP.</summary>
        public bool Kns => Key.StartsWith("TS-", StringComparison.Ordinal);

        /// <summary>Porta di controllo predefinita: Icom 50001 (UDP), Kenwood KNS 60000 (TCP).</summary>
        public int DefaultPort => Kns ? 60000 : 50001;

        /// <summary>Lunghezza massima di nome utente e password: Icom 16, Kenwood KNS 32.</summary>
        public int MaxCredential => Kns ? 32 : 16;

        public override string ToString() => Key;
    }

    public static class IcomRadioProfiles
    {
        public const string Auto = "Automatico";

        public static readonly IcomRadioProfile IC9700 = new("IC-9700", 0xA2, 3081, 3096, 160, 100, "144/430/1200 MHz", false);
        public static readonly IcomRadioProfile IC7610 = new("IC-7610", 0x98, 3078, 3095, 200, 100, "HF+50 MHz", false);
        public static readonly IcomRadioProfile IC7760 = new("IC-7760", 0xB2, 3092, 3099, 200, 200, "HF+50 MHz", false);
        public static readonly IcomRadioProfile IC7300MK2 = new("IC-7300MK2", 0xB6, 3094, 3100, 160, 100, "HF+50/70 MHz", false);
        public static readonly IcomRadioProfile IC705 = new("IC-705", 0xA4, 3085, 3097, 160, 10, "HF/50/144/430 MHz", true);
        // IC-905: tra i modelli «Network» di Hamlib (3098). Scopio con frequenze a 6 byte sopra i 10 GHz: per ora niente panadapter.
        public static readonly IcomRadioProfile IC905 = new("IC-905", 0xAC, 3090, 3098, 0, 10, "144 MHz - 10 GHz", false);
        // Kenwood TS-890S: presa LAN con KNS (TCP 60000 per il CAT, UDP 60001 per l'audio VoIP a 16 kHz).
        // Hamlib ha il modello 2041 (CAT testuale) ma non l'accesso KNS: l'accesso lo fa il programma (KenwoodKnsLink).
        public static readonly IcomRadioProfile TS890S = new("TS-890S", 0x00, 2041, 0, 0, 100, "HF/50/70 MHz", false);

        /// <summary>Le radio del collegamento diretto, nell'ordine dei menu.</summary>
        public static readonly IReadOnlyList<IcomRadioProfile> All = new[] { IC9700, IC7610, IC7760, IC7300MK2, IC705, IC905, TS890S };

        /// <summary>Voci del menu: «Automatico» e poi le radio.</summary>
        public static IReadOnlyList<string> Choices => new[] { Auto }.Concat(All.Select(p => p.Key)).ToList();

        public static IcomRadioProfile? ByKey(string? key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            string k = Norm(key);
            return All.FirstOrDefault(p => Norm(p.Key) == k);
        }

        public static IcomRadioProfile? ByCiv(byte addr) => addr == 0 ? null : All.FirstOrDefault(p => p.CivAddr == addr);

        /// <summary>
        /// 0.6.0: dall'identificativo che la radio dà al comando CI-V 19 00 (è l'indirizzo di fabbrica del modello,
        /// anche se nel menu l'indirizzo è stato cambiato). 94h è l'IC-7300: in rete può essere solo un IC-7300MK2,
        /// perché l'IC-7300 non ha la presa LAN.
        /// </summary>
        public static IcomRadioProfile? ByTransceiverId(int id) => id == 0x94 ? IC7300MK2 : id is > 0 and < 0x100 ? ByCiv((byte)id) : null;

        /// <summary>
        /// 0.6.0: riconoscimento della radio senza sceglierla nelle impostazioni. Prima il nome con cui si presenta in rete
        /// («IC-7300MK2»), poi l'identificativo del comando 19 00, per ultimo l'indirizzo CI-V annunciato
        /// (che l'utente può aver cambiato nel menu, quindi è il dato meno sicuro).
        /// </summary>
        public static IcomRadioProfile? Detect(string? name, int transceiverId, byte announcedCiv)
            => ByRadioName(name) ?? ByTransceiverId(transceiverId) ?? ByTransceiverId(announcedCiv);

        /// <summary>Dal nome con cui la radio si presenta in rete («IC-7300MK2», «IC-9700»…).</summary>
        public static IcomRadioProfile? ByRadioName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string n = Norm(name);
            // prima il nome esatto (IC-7300MK2 prima di un eventuale IC-7300), poi l'inizio
            return All.FirstOrDefault(p => Norm(p.Key) == n) ?? All.OrderByDescending(p => p.Key.Length).FirstOrDefault(p => n.StartsWith(Norm(p.Key), StringComparison.Ordinal));
        }

        public static IcomRadioProfile? ByHamlibModel(int model) => model <= 0 ? null : All.FirstOrDefault(p => p.HamlibModel == model || p.HamlibNetModel == model);

        private static string Norm(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

        /// <summary>Bit delle frequenze di campionamento nel pacchetto delle capacità (Hamlib network_proto.h).</summary>
        public static int RateFromBitmap(ushort bitmap, int preferred)
        {
            if (bitmap == 0) return preferred;
            // niente 24 kHz: con LPCM 16 bit mono fa esattamente 48000 byte/s, combinazione che le radio accettano
            // senza poi mandare audio (Hamlib, rigs/icom/ICOM.md)
            var bits = new (ushort bit, int hz)[] { (0x0800, 48000), (0x0200, 16000), (0x0100, 8000) };
            if (bits.Any(b => b.hz == preferred && (bitmap & b.bit) != 0)) return preferred;
            foreach (var (bit, hz) in bits) if ((bitmap & bit) != 0) return hz;
            return preferred;
        }
    }
}
