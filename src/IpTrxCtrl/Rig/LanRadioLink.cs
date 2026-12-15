using System;
using IpTrxCtrl.Core;

namespace IpTrxCtrl.Rig
{
    /// <summary>
    /// 0.5.0: radio collegata in rete senza cavi al PC (Icom con il protocollo RS-BA1, Kenwood TS-890S con KNS).
    /// Dà al resto del programma lo stesso aspetto: CAT come flusso di byte (per rigctld tramite il ponte TCP locale)
    /// e audio a 8 kHz (la «scheda audio» della radio).
    /// </summary>
    public abstract class LanRadioLink : IDisposable
    {
        /// <summary>Il collegamento in rete attivo (uno per volta).</summary>
        public static LanRadioLink? Current { get; protected set; }

        /// <summary>Frequenza di lavoro del programma: l'audio della radio si ricampiona da e verso questa.</summary>
        public const int Rate = 8000;

        private readonly string _logPrefix;
        protected LanRadioLink(string logPrefix) { _logPrefix = logPrefix; Status = logPrefix + ": avvio…"; }

        public string Status { get; private set; }
        public abstract bool CivReady { get; }
        public abstract bool AudioReady { get; }
        public string RadioName { get; protected set; } = "";
        /// <summary>Indirizzo CI-V annunciato (solo Icom; 0 per le altre).</summary>
        public byte RadioCivAddr { get; protected set; }
        /// <summary>Profilo della radio collegata, o quello scelto a mano.</summary>
        public IcomRadioProfile? Profile { get; protected set; }

        /// <summary>Byte del CAT arrivati dalla radio (risposte e dati non richiesti).</summary>
        public event Action<byte[]>? CivReceived;
        /// <summary>Audio ricevuto dalla radio: campioni a 8 kHz.</summary>
        public event Action<short[]>? AudioReceived;
        public event Action<string>? StatusChanged;
        public event Action<IcomRadioProfile?>? ProfileDetected;
        /// <summary>Righe dello scopio (Icom CI-V 27 00): vanno al panadapter e non a rigctld.</summary>
        public event Action<byte[]>? ScopeReceived;

        protected bool HasScopeListener => ScopeReceived != null;
        protected void RaiseCiv(byte[] d) { try { CivReceived?.Invoke(d); } catch { } }
        protected void RaiseAudio(short[] pcm) { try { AudioReceived?.Invoke(pcm); } catch { } }
        protected void RaiseScope(byte[] f) { try { ScopeReceived?.Invoke(f); } catch { } }
        protected void RaiseProfile() { try { ProfileDetected?.Invoke(Profile); } catch { } }

        protected void SetStatus(string s)
        {
            if (s == Status) return;
            Status = s;
            SessionLog.Write(_logPrefix + " " + s);
            try { StatusChanged?.Invoke(s); } catch { }
        }

        /// <summary>Comando CAT verso la radio.</summary>
        public abstract void SendCiv(byte[] data);
        /// <summary>Audio da trasmettere: campioni a 8 kHz.</summary>
        public abstract void SendAudio(short[] pcm);
        public abstract void Dispose();

        protected void ClearCurrent() { if (ReferenceEquals(Current, this)) Current = null; }
    }
}
