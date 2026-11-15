using RavenCommander.Core.Localization;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using RavenCommander.Core;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace RavenCommander.Network;

/// <summary>A key held by the agent: its public key blob (SSH wire format) and comment.</summary>
public sealed record AgentIdentity(byte[] KeyBlob, string Comment)
{
    /// <summary>The key type from the blob ("ssh-ed25519", "ssh-rsa", "ecdsa-sha2-nistp256" …).</summary>
    public string KeyType => SshAgent.ReadString(KeyBlob, 0, out _) is { } t ? Encoding.ASCII.GetString(t) : string.Empty;
}

/// <summary>
/// N02: a client of the OpenSSH agent protocol over its Unix socket ($SSH_AUTH_SOCK). The private keys
/// never leave the agent: it lists the public keys and signs the authentication data.
/// </summary>
[Requirement("N02")]
public sealed class SshAgent(string socketPath)
{
    private const byte Failure = 5;
    private const byte RequestIdentities = 11;
    private const byte IdentitiesAnswer = 12;
    private const byte SignRequest = 13;
    private const byte SignResponse = 14;
    public const uint RsaSha2_256 = 2;
    public const uint RsaSha2_512 = 4;

    public string SocketPath { get; } = socketPath;

    /// <summary>The agent of the session, when $SSH_AUTH_SOCK points to a socket.</summary>
    public static SshAgent? FromEnvironment() =>
        Environment.GetEnvironmentVariable("SSH_AUTH_SOCK") is { Length: > 0 } path && File.Exists(path) ? new SshAgent(path) : null;

    public IReadOnlyList<AgentIdentity> ListIdentities()
    {
        var reply = Request([RequestIdentities]);
        if (reply.Length == 0 || reply[0] != IdentitiesAnswer)
            return [];
        var count = BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(1));
        var offset = 5;
        var result = new List<AgentIdentity>();
        for (var i = 0; i < count; i++)
        {
            var blob = ReadString(reply, offset, out offset) ?? throw new InvalidDataException(Loc.T("Invalid ssh-agent response."));
            var comment = ReadString(reply, offset, out offset) ?? throw new InvalidDataException(Loc.T("Invalid ssh-agent response."));
            result.Add(new AgentIdentity(blob, Encoding.UTF8.GetString(comment)));
        }
        return result;
    }

    /// <summary>The signature blob (string algorithm, string signature) of <paramref name="data"/> with the key.</summary>
    public byte[] Sign(byte[] keyBlob, byte[] data, uint flags)
    {
        var message = new List<byte> { SignRequest };
        AppendString(message, keyBlob);
        AppendString(message, data);
        var f = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(f, flags);
        message.AddRange(f);
        var reply = Request([.. message]);
        if (reply.Length == 0 || reply[0] == Failure || reply[0] != SignResponse)
            throw new InvalidOperationException(Loc.T("ssh-agent did not sign the request (locked or awaiting confirmation?)."));
        return ReadString(reply, 1, out _) ?? throw new InvalidDataException(Loc.T("Invalid ssh-agent response."));
    }

    private byte[] Request(byte[] body)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(SocketPath));
        socket.ReceiveTimeout = socket.SendTimeout = 30_000;
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)body.Length);
        body.CopyTo(frame, 4);
        socket.Send(frame);
        var header = ReceiveExactly(socket, 4);
        var length = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (length > 256 * 1024)
            throw new InvalidDataException(Loc.T("ssh-agent response too large."));
        return ReceiveExactly(socket, (int)length);
    }

    private static byte[] ReceiveExactly(Socket socket, int count)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = socket.Receive(buffer, read, count - read, SocketFlags.None);
            if (n == 0)
                throw new IOException(Loc.T("ssh-agent closed the connection."));
            read += n;
        }
        return buffer;
    }

    internal static byte[]? ReadString(byte[] data, int offset, out int next)
    {
        next = offset;
        if (offset + 4 > data.Length)
            return null;
        var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
        if (length > data.Length - offset - 4)
            return null;
        next = offset + 4 + (int)length;
        return data.AsSpan(offset + 4, (int)length).ToArray();
    }

    private static void AppendString(List<byte> target, byte[] value)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)value.Length);
        target.AddRange(length);
        target.AddRange(value);
    }

    /// <summary>One key source per agent key, for SSH.NET's public key authentication.</summary>
    public IReadOnlyList<IPrivateKeySource> KeySources() => [.. ListIdentities().Select(i => new AgentKey(this, i))];

    private sealed class AgentKey(SshAgent agent, AgentIdentity identity) : IPrivateKeySource
    {
        // RSA keys sign with SHA-2 when the server accepts it (newer OpenSSH refuses ssh-rsa/SHA-1)
        public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; } = identity.KeyType == "ssh-rsa"
            ?
            [
                new AgentAlgorithm("rsa-sha2-512", agent, identity, RsaSha2_512),
                new AgentAlgorithm("rsa-sha2-256", agent, identity, RsaSha2_256),
                new AgentAlgorithm("ssh-rsa", agent, identity, 0),
            ]
            : [new AgentAlgorithm(identity.KeyType, agent, identity, 0)];
    }

    private sealed class AgentAlgorithm(string name, SshAgent agent, AgentIdentity identity, uint flags) : HostAlgorithm(name)
    {
        public override byte[] Data => identity.KeyBlob;
        public override byte[] Sign(byte[] data) => agent.Sign(identity.KeyBlob, data, flags);
        public override bool VerifySignature(byte[] data, byte[] signature) => throw new NotSupportedException();
    }
}
