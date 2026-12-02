using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SilentDeskPet.Platform
{
    public readonly struct BridgeEvent
    {
        public readonly string Event;
        public readonly string Detail;
        public BridgeEvent(string eventName, string detail) { Event = eventName; Detail = detail; }
    }

    public sealed class BridgeServer : IDisposable
    {
        public const string DefaultPipeName = "SilentDeskPet.Bridge.v1";
        private const int MaxMessageBytes = 2048;
        private readonly string pipeName;
        private readonly object gate = new object();
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly ConcurrentQueue<BridgeEvent> events = new ConcurrentQueue<BridgeEvent>();
        private NamedPipeServerStream active;
        private Thread thread;
        private bool disposed;

        public BridgeServer(string pipeName = DefaultPipeName)
        {
            if (string.IsNullOrWhiteSpace(pipeName)) throw new ArgumentException("A pipe name is required.", nameof(pipeName));
            this.pipeName = pipeName;
        }

        public void Start()
        {
            lock (gate)
            {
                if (disposed || thread != null) return;
                thread = new Thread(Run) { IsBackground = true, Name = "SilentDeskPet.BridgeServer" };
                thread.Start();
            }
        }

        private void Run()
        {
            try { AcceptAsync(cancellation.Token).GetAwaiter().GetResult(); }
            // No background pipe failure may escape into the desktop application.
            catch (Exception) { }
            finally { cancellation.Dispose(); }
        }

        private async Task AcceptAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using (var stream = new NamedPipeServerStream(pipeName, PipeDirection.In, 4,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                    {
                        lock (gate)
                        {
                            if (disposed) return;
                            active = stream;
                        }
                        await stream.WaitForConnectionAsync(token).ConfigureAwait(false);
                        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                        using (timeout.Token.Register(() => CloseStream(stream)))
                        {
                            // Bound the entire connection, including clients that trickle bytes forever.
                            timeout.CancelAfter(500);
                            await ReadClientAsync(stream, timeout.Token).ConfigureAwait(false);
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
                finally { lock (gate) active = null; }
                // Avoid spinning if another process owns or denies access to the pipe.
                await Task.Delay(25, token).ConfigureAwait(false);
            }
        }

        private async Task ReadClientAsync(Stream stream, CancellationToken token)
        {
            var buffer = new byte[MaxMessageBytes];
            int count = 0, lineStart = 0;
            try
            {
                while (count < buffer.Length)
                {
                    int read = await stream.ReadAsync(buffer, count, buffer.Length - count, token).ConfigureAwait(false);
                    if (read == 0) break;
                    int start = count;
                    count += read;
                    for (int i = start; i < count; i++)
                        if (buffer[i] == '\r' || buffer[i] == '\n')
                        {
                            EnqueueLine(buffer, lineStart, i - lineStart);
                            lineStart = i + 1;
                        }
                }
            }
            finally { EnqueueLine(buffer, lineStart, count - lineStart); }
        }

        private void EnqueueLine(byte[] buffer, int start, int length)
        {
            if (length == 0 || !TryParseMessage(Encoding.UTF8.GetString(buffer, start, length), out var item)) return;
            while (events.Count >= 32 && events.TryDequeue(out _)) { }
            events.Enqueue(item);
        }

        public bool TryDequeue(out BridgeEvent item) => events.TryDequeue(out item);

        public static bool TryParseMessage(string line, out BridgeEvent parsed)
        {
            parsed = default;
            if (string.IsNullOrWhiteSpace(line)) return false;
            line = line.Trim();
            string eventName, detail = null;
            if (line[0] == '{')
            {
                if (!TryReadMessageObject(line, out eventName, out detail)) return false;
            }
            else
            {
                int colon = line.IndexOf(':');
                eventName = colon < 0 ? line : line.Substring(0, colon);
                if (colon >= 0) detail = line.Substring(colon + 1);
            }
            if (string.IsNullOrWhiteSpace(eventName)) return false;
            parsed = new BridgeEvent(eventName.Trim().ToLowerInvariant(), (detail ?? "").Trim().ToLowerInvariant());
            return true;
        }

        private static bool TryReadMessageObject(string text, out string eventName, out string detail)
        {
            eventName = detail = null;
            int at = 1;
            SkipWhitespace(text, ref at);
            if (Consume(text, ref at, '}')) return false;
            while (at < text.Length)
            {
                if (!ReadString(text, ref at, out var key)) return false;
                SkipWhitespace(text, ref at);
                if (!Consume(text, ref at, ':')) return false;
                SkipWhitespace(text, ref at);
                if (key == "event" || key == "detail")
                {
                    string value;
                    if (key == "detail" && ConsumeLiteral(text, ref at, "null")) value = null;
                    else if (!ReadString(text, ref at, out value)) return false;
                    if (key == "event") eventName = value; else detail = value;
                }
                else if (!SkipValue(text, ref at, 0)) return false;
                SkipWhitespace(text, ref at);
                if (Consume(text, ref at, '}')) return at == text.Length;
                if (!Consume(text, ref at, ',')) return false;
                SkipWhitespace(text, ref at);
            }
            return false;
        }

        private static bool ReadString(string text, ref int at, out string value)
        {
            value = null;
            if (!Consume(text, ref at, '"')) return false;
            var result = new StringBuilder();
            while (at < text.Length)
            {
                char c = text[at++];
                if (c == '"') { value = result.ToString(); return true; }
                if (c < ' ') return false;
                if (c != '\\') { result.Append(c); continue; }
                if (at >= text.Length) return false;
                switch (text[at++])
                {
                    case '"': result.Append('"'); break;
                    case '\\': result.Append('\\'); break;
                    case '/': result.Append('/'); break;
                    case 'b': result.Append('\b'); break;
                    case 'f': result.Append('\f'); break;
                    case 'n': result.Append('\n'); break;
                    case 'r': result.Append('\r'); break;
                    case 't': result.Append('\t'); break;
                    case 'u':
                        if (at + 4 > text.Length || !ushort.TryParse(text.Substring(at, 4), NumberStyles.AllowHexSpecifier,
                            CultureInfo.InvariantCulture, out var code)) return false;
                        result.Append((char)code); at += 4; break;
                    default: return false;
                }
            }
            return false;
        }

        private static bool SkipValue(string text, ref int at, int depth)
        {
            SkipWhitespace(text, ref at);
            if (at >= text.Length || depth > 16) return false;
            char c = text[at];
            if (c == '"') return ReadString(text, ref at, out _);
            if (c == '{' || c == '[')
            {
                at++;
                char end = c == '{' ? '}' : ']';
                SkipWhitespace(text, ref at);
                if (Consume(text, ref at, end)) return true;
                while (at < text.Length)
                {
                    if (c == '{')
                    {
                        if (!ReadString(text, ref at, out _)) return false;
                        SkipWhitespace(text, ref at);
                        if (!Consume(text, ref at, ':')) return false;
                    }
                    if (!SkipValue(text, ref at, depth + 1)) return false;
                    SkipWhitespace(text, ref at);
                    if (Consume(text, ref at, end)) return true;
                    if (!Consume(text, ref at, ',')) return false;
                    SkipWhitespace(text, ref at);
                }
                return false;
            }
            if (ConsumeLiteral(text, ref at, "true") || ConsumeLiteral(text, ref at, "false") || ConsumeLiteral(text, ref at, "null")) return true;
            Consume(text, ref at, '-');
            if (!Consume(text, ref at, '0'))
            {
                if (at >= text.Length || text[at] < '1' || text[at] > '9') return false;
                while (at < text.Length && text[at] >= '0' && text[at] <= '9') at++;
            }
            if (Consume(text, ref at, '.') && !ReadDigits(text, ref at)) return false;
            if (Consume(text, ref at, 'e') || Consume(text, ref at, 'E'))
            {
                if (!Consume(text, ref at, '+')) Consume(text, ref at, '-');
                if (!ReadDigits(text, ref at)) return false;
            }
            return true;
        }

        private static bool ReadDigits(string text, ref int at)
        {
            int start = at;
            while (at < text.Length && text[at] >= '0' && text[at] <= '9') at++;
            return at > start;
        }
        private static void SkipWhitespace(string text, ref int at)
        {
            while (at < text.Length && (text[at] == ' ' || text[at] == '\t' || text[at] == '\r' || text[at] == '\n')) at++;
        }
        private static bool Consume(string text, ref int at, char c)
        {
            if (at >= text.Length || text[at] != c) return false;
            at++; return true;
        }
        private static bool ConsumeLiteral(string text, ref int at, string literal)
        {
            if (at + literal.Length > text.Length || string.CompareOrdinal(text, at, literal, 0, literal.Length) != 0) return false;
            at += literal.Length; return true;
        }

        private static void CloseStream(NamedPipeServerStream stream)
        {
            try { stream?.Dispose(); }
            catch (Exception) { }
        }

        public void Dispose()
        {
            try
            {
                Thread worker;
                lock (gate)
                {
                    if (disposed) return;
                    disposed = true;
                    cancellation.Cancel();
                    CloseStream(active);
                    worker = thread;
                }
                if (worker == null) cancellation.Dispose();
                else if (worker != Thread.CurrentThread) worker.Join(250);
            }
            catch (Exception) { }
        }
    }
}
