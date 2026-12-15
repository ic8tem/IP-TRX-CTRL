using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace IpTrxCtrl.Net
{
    /// <summary>
    /// 0.5.0: canale in memoria tra il client e il server interno dello stesso programma (client diretto alla radio
    /// Icom in rete). Stessi messaggi del canale cifrato, senza rete né cifratura: non lascia mai il processo.
    /// </summary>
    public sealed class LocalChannel : IMsgChannel
    {
        private readonly System.Threading.Channels.Channel<byte[]> _in, _out;
        private int _closed;

        public ChannelKind Kind { get; }
        public IPEndPoint Remote { get; } = new(IPAddress.Loopback, 0);
        public IPEndPoint? Local => Remote;

        private LocalChannel(ChannelKind kind, System.Threading.Channels.Channel<byte[]> inbound, System.Threading.Channels.Channel<byte[]> outbound)
        {
            Kind = kind; _in = inbound; _out = outbound;
        }

        /// <summary>Due capi collegati: quello che scrive uno lo legge l'altro.</summary>
        public static (LocalChannel client, LocalChannel server) Pair(ChannelKind kind)
        {
            // l'audio non deve accumulare ritardo: oltre 2 s in coda si scartano i più vecchi
            var opts = new System.Threading.Channels.BoundedChannelOptions(kind == ChannelKind.Audio ? 100 : 4096)
            {
                FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            };
            var toServer = System.Threading.Channels.Channel.CreateBounded<byte[]>(opts);
            var toClient = System.Threading.Channels.Channel.CreateBounded<byte[]>(opts);
            return (new LocalChannel(kind, toClient, toServer), new LocalChannel(kind, toServer, toClient));
        }

        public Task SendAsync(byte[] plain, CancellationToken ct = default)
        {
            if (Volatile.Read(ref _closed) != 0) throw new ObjectDisposedException(nameof(LocalChannel));
            if (!_out.Writer.TryWrite((byte[])plain.Clone())) throw new ObjectDisposedException(nameof(LocalChannel));
            return Task.CompletedTask;
        }

        public async Task<byte[]?> ReceiveAsync(CancellationToken ct)
        {
            try { return await _in.Reader.ReadAsync(ct); }
            catch (System.Threading.Channels.ChannelClosedException) { return null; }
            catch (OperationCanceledException) { return null; }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            _out.Writer.TryComplete();
            _in.Writer.TryComplete();
        }
    }
}
