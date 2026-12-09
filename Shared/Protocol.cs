using System.Globalization;
using System.Text;
using System.Text.Json;

// This file is shared by BOTH applications (the Server project and the Clothing Store / Client project).
// It is linked into each .csproj, so the two sides always speak exactly the same protocol.
namespace UrbanWear.Shared
{
    /// <summary>All message kinds used by the Urban Wear network protocol.</summary>
    public static class MsgType
    {
        public const string Hello = "HELLO";        // client -> server : "my name is ..."
        public const string Order = "ORDER";        // client -> server : a completed sale
        public const string LowStock = "LOWSTOCK";  // client -> server -> everybody : an item is running out
        public const string Chat = "CHAT";          // any direction     : free text (broadcast by the server)
        public const string Ack = "ACK";            // server -> client  : confirmation / reply
        public const string Notify = "NOTIFY";      // server -> clients : notification about another cashier
        public const string Bye = "BYE";            // client -> server  : graceful disconnect
        public const string Shutdown = "SHUTDOWN";  // server -> clients : the server is stopping
    }

    /// <summary>One message. It is sent as UTF-8 JSON inside a length-prefixed frame.</summary>
    public sealed class NetMessage
    {
        public string Type { get; set; }
        public string Sender { get; set; }
        public string Text { get; set; }
        public int OrderId { get; set; }
        public decimal Total { get; set; }
        public DateTime Time { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// Message framing for the TCP byte stream.
    /// TCP has no message boundaries, so every message is sent as:
    ///     [4 bytes: length of the payload, big-endian][payload: UTF-8 JSON]
    /// The receiver first reads exactly 4 bytes, then exactly that many payload bytes.
    /// </summary>
    public static class Protocol
    {
        public const int DefaultPort = 5000;
        public const int MaxMessageBytes = 64 * 1024;   // protection against corrupt / hostile length values

        public static string Money(decimal value) => value.ToString("C2", CultureInfo.GetCultureInfo("en-US"));

        /// <summary>Message -> bytes (4-byte length + UTF-8 JSON) ready for one WriteAsync call.</summary>
        public static byte[] Encode(NetMessage message)
        {
            byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message));   // Encoding.UTF8.GetBytes
            if (payload.Length > MaxMessageBytes)
                throw new InvalidDataException("The message is too large (" + payload.Length + " bytes).");

            byte[] frame = new byte[4 + payload.Length];
            int len = payload.Length;
            frame[0] = (byte)(len >> 24);
            frame[1] = (byte)(len >> 16);
            frame[2] = (byte)(len >> 8);
            frame[3] = (byte)len;
            Buffer.BlockCopy(payload, 0, frame, 4, payload.Length);
            return frame;
        }

        /// <summary>
        /// Writes one framed message with a single WriteAsync. Callers that may write to the same stream from
        /// several tasks must serialize the calls (the Server and the Client both use a SemaphoreSlim),
        /// otherwise two messages could be interleaved and corrupt the stream.
        /// </summary>
        public static async Task WriteMessageAsync(Stream stream, NetMessage message, CancellationToken token)
        {
            byte[] frame = Encode(message);
            await stream.WriteAsync(frame, 0, frame.Length, token);
            await stream.FlushAsync(token);
        }

        /// <summary>
        /// Reads one framed message. Returns null when the remote side closed the connection cleanly
        /// (no bytes were available). Throws IOException when the connection ends in the middle of a message and
        /// InvalidDataException when the frame is invalid.
        /// </summary>
        public static async Task<NetMessage> ReadMessageAsync(Stream stream, CancellationToken token)
        {
            byte[] header = new byte[4];
            if (!await ReadExactAsync(stream, header, 4, token))
                return null;                                            // remote disconnect

            int length = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
            if (length <= 0 || length > MaxMessageBytes)
                throw new InvalidDataException("Invalid message length: " + length);

            byte[] payload = new byte[length];
            if (!await ReadExactAsync(stream, payload, length, token))
                throw new IOException("The connection was closed in the middle of a message.");

            string json = Encoding.UTF8.GetString(payload);             // Encoding.UTF8.GetString
            NetMessage message = JsonSerializer.Deserialize<NetMessage>(json);
            if (message == null || string.IsNullOrEmpty(message.Type))
                throw new InvalidDataException("The message has no type.");
            return message;
        }

        /// <summary>Reads exactly 'count' bytes (a single ReadAsync may return fewer). False = stream ended before the first byte.</summary>
        private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, int count, CancellationToken token)
        {
            int read = 0;
            while (read < count)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(read, count - read), token);
                if (n == 0)
                {
                    if (read == 0) return false;
                    throw new IOException("The connection was closed in the middle of a message.");
                }
                read += n;
            }
            return true;
        }
    }
}
