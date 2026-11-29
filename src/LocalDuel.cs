using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

internal sealed class DuelSetup
{
    public string Directory;
    public string Player;
    public string Opponent;
    public string BotArguments;
    public string DuelSeed;
    public int BotSeed;
    public ushort Version;
    public byte[] Deck;
    public bool First;
    public bool SkipDeckCheck;
    public bool KeepDeckOrder;
}

internal sealed class Decision
{
    public readonly int Packet;
    public readonly byte[] Response;
    public readonly string Label;

    public Decision(int packet, byte[] response, string label)
    {
        Packet = packet;
        Response = (byte[])response.Clone();
        Label = label;
    }
}

internal sealed class LocalDuel : IDisposable
{
    private readonly DuelSetup setup;
    private readonly Action<Process> track;
    private readonly object resources = new object();
    private readonly object sending = new object();
    private readonly Queue<byte[]> incoming = new Queue<byte[]>();
    private readonly byte[][] expected;
    private readonly Decision[] responses;
    private TcpClient client;
    private NetworkStream stream;
    private Process server;
    private Process bot;
    private volatile bool disposed;
    private volatile bool restored;
    private volatile string failure;

    private readonly string botFile;

    public LocalDuel(DuelSetup setup, Action<Process> track, byte[][] expected, Decision[] responses,
        string botFile = "WindBot.Combo.exe")
    {
        this.setup = setup;
        this.track = track;
        this.expected = expected;
        this.responses = responses;
        this.botFile = botFile;
    }

    public bool Restored { get { return restored; } }
    public string Failure { get { return failure; } }

    public void Start()
    {
        new Thread(Run) { IsBackground = true, Name = "YGOPro2 combo duel" }.Start();
    }

    public byte[] NextPacket()
    {
        lock (incoming)
            return incoming.Count == 0 ? null : incoming.Dequeue();
    }

    public bool Respond(byte[] response)
    {
        try
        {
            Send(1, response);
            return true;
        }
        catch (Exception error)
        {
            if (!disposed)
                failure = error.Message;
            return false;
        }
    }

    private void Run()
    {
        try
        {
            Process localServer;
            lock (resources)
            {
                if (disposed)
                    return;
                string arguments = "0 -1 5 0 F " + (setup.SkipDeckCheck ? "T" : "F") + " " +
                    (setup.KeepDeckOrder ? "T" : "F") + " 8000 5 1 0 0 " + setup.DuelSeed;
                server = localServer = StartProcess(setup.Directory, "AI.Server.exe", arguments, true);
                if (track != null)
                    track(server);
            }

            int port;
            if (!int.TryParse(localServer.StandardOutput.ReadLine(), NumberStyles.None,
                CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
                throw new IOException("AI.Server 未返回有效端口。");

            lock (resources)
            {
                if (disposed)
                    return;
                client = new TcpClient { NoDelay = true, SendTimeout = 2000 };
                client.Connect(IPAddress.Loopback, port);
                stream = client.GetStream();
            }

            Send(16, FixedUnicode(setup.Player));
            var join = new byte[48];
            join[0] = (byte)setup.Version;
            join[1] = (byte)(setup.Version >> 8);
            join[2] = join[3] = 204;
            Send(18, join);
            RunPackets(port);
        }
        catch (Exception error)
        {
            if (!disposed)
                failure = error.Message;
        }
        finally
        {
            Dispose();
        }
    }

    private void RunPackets(int port)
    {
        bool started = false;
        bool ended = false;
        int packetIndex = 0;
        int responseIndex = 0;
        while (!disposed)
        {
            byte[] packet = ReadPacket();
            switch (packet[0])
            {
                case 1: // STOC_GAME_MSG
                    if (packet.Length < 2)
                        throw new IOException("收到空的决斗消息。");
                    var message = new byte[packet.Length - 1];
                    Buffer.BlockCopy(packet, 1, message, 0, message.Length);
                    if (expected != null && !restored)
                    {
                        Verify(message, expected[packetIndex], packetIndex);
                        if (responseIndex < responses.Length && responses[responseIndex].Packet == packetIndex)
                            Send(1, responses[responseIndex++].Response);
                        ++packetIndex;
                        if (packetIndex == expected.Length)
                            restored = true;
                    }
                    else
                    {
                        lock (incoming)
                            incoming.Enqueue(message);
                    }
                    ended |= message[0] == 5; // MSG_WIN
                    break;
                case 2: // STOC_ERROR_MSG
                    throw new IOException(packet.Length > 1 && packet[1] == 2
                        ? "卡组未通过人机房间的检查。" : "本地人机房间拒绝了连接或操作。");
                case 3: // STOC_SELECT_HAND
                    Send(3, new byte[] { 2 }); // Rock beats WindBot's scissors.
                    break;
                case 4: // STOC_SELECT_TP
                    Send(4, new byte[] { setup.First ? (byte)1 : (byte)0 });
                    break;
                case 19: // STOC_TYPE_CHANGE
                    if (packet.Length < 2 || packet[1] != 0x10 || bot != null)
                        throw new IOException("无法取得本地练习房间的主机位置。");
                    Send(2, setup.Deck);
                    Send(34, null);
                    lock (resources)
                    {
                        if (disposed)
                            return;
                        string arguments = setup.BotArguments + " Hand=1 Host=127.0.0.1 Port=" +
                            port.ToString(CultureInfo.InvariantCulture) + " Chat=False ComboSeed=" +
                            setup.BotSeed.ToString(CultureInfo.InvariantCulture);
                        bot = StartProcess(Path.Combine(setup.Directory, "WindBot"), botFile, arguments, false);
                        if (track != null)
                            track(bot);
                    }
                    break;
                case 22: // STOC_DUEL_END
                    if (!ended)
                        throw new IOException("本地决斗提前结束。");
                    return;
                case 24: // STOC_TIME_LIMIT
                    Send(21, null);
                    break;
                case 33: // STOC_HS_PLAYER_CHANGE
                    if (packet.Length == 2 && packet[1] == 0x19 && !started)
                    {
                        Send(37, null);
                        started = true;
                    }
                    break;
            }
        }
    }

    private static void Verify(byte[] actual, byte[] prior, int index)
    {
        if (actual.Length == prior.Length)
        {
            int i = 0;
            while (i < actual.Length && actual[i] == prior[i])
                ++i;
            if (i == actual.Length)
                return;
        }
        throw new IOException("重建对局时消息不一致（第 " + (index + 1) + " 条，" + prior[0] + " / " + actual[0] + "）。");
    }

    private byte[] ReadPacket()
    {
        int low = stream.ReadByte();
        int high = stream.ReadByte();
        if (low < 0 || high < 0 || (low | high) == 0)
            throw new EndOfStreamException("本地决斗连接已关闭。");
        var packet = new byte[low | high << 8];
        for (int offset = 0; offset < packet.Length;)
        {
            int count = stream.Read(packet, offset, packet.Length - offset);
            if (count == 0)
                throw new EndOfStreamException("本地决斗消息接收中断。");
            offset += count;
        }
        return packet;
    }

    private void Send(byte type, byte[] data)
    {
        int length = 1 + (data == null ? 0 : data.Length);
        if (length > ushort.MaxValue)
            throw new IOException("本地决斗消息过长。");
        var wire = new byte[length + 2];
        wire[0] = (byte)length;
        wire[1] = (byte)(length >> 8);
        wire[2] = type;
        if (data != null)
            Buffer.BlockCopy(data, 0, wire, 3, data.Length);
        lock (sending)
            stream.Write(wire, 0, wire.Length);
    }

    private static byte[] FixedUnicode(string value)
    {
        var buffer = new byte[40];
        Encoding.Unicode.GetBytes(value, 0, Math.Min(19, value.Length), buffer, 0);
        return buffer;
    }

    private static Process StartProcess(string directory, string name, string arguments, bool redirectOutput)
    {
        return Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(directory, name),
            WorkingDirectory = directory,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = redirectOutput
        });
    }

    public void Dispose()
    {
        lock (resources)
        {
            if (disposed)
                return;
            disposed = true;
            if (client != null)
                client.Close();
            Stop(bot);
            Stop(server);
        }
    }

    private static void Stop(Process process)
    {
        if (process == null)
            return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(1000);
            }
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally
        {
            process.Dispose();
        }
    }
}
