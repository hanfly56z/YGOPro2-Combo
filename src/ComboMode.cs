using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using YGOSharp;
using YGOSharp.OCGWrapper.Enums;

public static class ComboMode
{
    private static readonly List<byte[]> packets = new List<byte[]>();
    private static readonly List<Decision> decisions = new List<Decision>();
    private static DuelSetup setup;
    private static LocalDuel live;
    private static LocalDuel rebuilding;
    private static DateTime deadline;
    private static int rewindTo;
    private static int pending = -1;
    private static bool choosing;
    private static bool choosingDeck;
    private static bool first = true;
    private static bool automatic;
    private static bool history;
    private static bool ended;
    private static Rect mouseArea;
    private static Vector2 scroll;
    private static Vector2 deckScroll;
    private static string[] decks = new string[0];
    private static string selectedDeck;
    private static string status;
    private static GUISkin skin;
    private static GUIStyle historyRow;
    private static Font chineseFont;

    public static bool Active() { return live != null && Program.I().ocgcore.isShowed; }

    public static bool StartFromAi(string command, bool noCheck, bool noShuffle)
    {
        if (!choosing)
            return false;
        if (live != null)
            return true;

        var deck = selectedDeck == null ? new Deck() : new Deck(Path.Combine("deck", selectedDeck + ".ydk"));
        if (deck.Main.Count == 0)
        {
            status = "请先在卡组管理中选用一副卡组。";
            return true;
        }
        byte[] seeds = new byte[36];
        new System.Security.Cryptography.RNGCryptoServiceProvider().GetBytes(seeds);

        Program.I().aiRoom.killServerProcess();
        command = command.Replace('\'', '"');
        setup = new DuelSetup
        {
            Directory = Directory.GetCurrentDirectory(),
            Player = Config.Get("name", "玩家"),
            Opponent = BotName(command),
            BotArguments = command,
            Version = (ushort)Config.ClientVersion,
            Deck = EncodeDeck(deck),
            DuelSeed = Convert.ToBase64String(seeds, 0, 32),
            BotSeed = BitConverter.ToInt32(seeds, 32),
            First = first,
            SkipDeckCheck = noCheck,
            KeepDeckOrder = noShuffle
        };
        live = new LocalDuel(setup, ChildProcessTracker.AddProcess, null, null);
        deadline = DateTime.UtcNow.AddSeconds(15);
        status = "正在启动本地练习…";
        live.Start();
        return true;
    }

    private static byte[] EncodeDeck(Deck deck)
    {
        using (var output = new MemoryStream())
        using (var writer = new BinaryWriter(output))
        {
            writer.Write(deck.Main.Count + deck.Extra.Count);
            writer.Write(deck.Side.Count);
            foreach (int id in deck.Main) writer.Write(id);
            foreach (int id in deck.Extra) writer.Write(id);
            foreach (int id in deck.Side) writer.Write(id);
            return output.ToArray();
        }
    }

    private static string BotName(string command)
    {
        var match = System.Text.RegularExpressions.Regex.Match(command, "(?:^| )Name=\"?([^\" ]+)");
        return match.Success ? match.Groups[1].Value : "WindBot";
    }

    public static void Update()
    {
        Program game = Program.I();
        if (game == null || game.menu == null || game.aiRoom == null || game.ocgcore == null)
            return;
        if (choosing && !game.aiRoom.isShowed && live == null)
        {
            choosing = choosingDeck = false;
            status = null;
        }
        if (live == null)
            return;

        if (rebuilding != null)
        {
            if (rebuilding.Failure == null && rebuilding.Restored)
                FinishRewind(game.ocgcore);
            else if (rebuilding.Failure != null || DateTime.UtcNow > deadline)
            {
                status = "回退失败，已保留当前进度。" + (rebuilding.Failure ?? "重建超时。");
                rebuilding.Dispose();
                rebuilding = null;
            }
            return;
        }

        byte[] packet;
        while ((packet = live.NextPacket()) != null)
        {
            if (!game.ocgcore.isShowed)
                ShowDuel(game);
            packets.Add(packet);
            ComboView.Enqueue(game.ocgcore, packet);
            if (IsPrompt(packet[0]))
                pending = packets.Count - 1;
            if (packet[0] == (byte)GameMessage.Retry)
                status = "引擎拒绝了这次选择，可以回退后重选。";
            if (packet[0] == (byte)GameMessage.Win)
            {
                ended = true;
                pending = -1;
                status = "决斗结束，仍可回退。";
            }
        }

        if (!game.ocgcore.isShowed && (live.Failure != null || DateTime.UtcNow > deadline))
        {
            string error = live.Failure ?? "等待人机就绪超时。";
            Close();
            status = "启动失败。" + error;
        }
        else if (!ended && live.Failure != null)
            status = "本地决斗中断，可以回退重建。" + live.Failure;

        if (Active() && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) &&
            Input.GetKeyDown(KeyCode.Z))
            Undo();
    }

    private static void ShowDuel(Program game)
    {
        Ocgcore core = game.ocgcore;
        game.room.mode = 0;
        core.name_0 = core.name_0_c = setup.Player;
        core.name_1 = core.name_1_c = setup.Opponent;
        core.name_0_tag = core.name_1_tag = "---";
        core.returnServant = game.aiRoom;
        core.timeLimit = 0;
        core.handler = null;
        core.InAI = true;
        core.shiftCondition(Ocgcore.Condition.duel);
        game.shiftToServant(core);
        game.cardDescription.clearAllLog();
        status = null;
    }

    public static bool BeforeResponse(Ocgcore core, byte[] response)
    {
        if (!Active())
            return true;
        if (rebuilding != null || pending < 0 || pending != ComboView.CurrentIndex(core) ||
            (!automatic && MouseOverControls() && Input.GetMouseButtonUp(0)) || response.Length > 64)
            return false;
        if (!live.Respond(response))
            return false;
        string label = automatic ? null : Label(core, response);
        decisions.Add(new Decision(pending, response, label));
        pending = -1;
        status = null;
        return true;
    }

    public static void AutomaticResponse(Ocgcore core, byte[] response)
    {
        automatic = true;
        try { core.sendReturn(response); }
        finally { automatic = false; }
    }

    public static bool Undo()
    {
        if (!Active())
            return false;
        for (int i = decisions.Count - 1; i >= 0; --i)
        {
            if (decisions[i].Label != null)
            {
                Rewind(i);
                break;
            }
        }
        return true;
    }

    private static void Rewind(int index)
    {
        if (rebuilding != null)
            return;
        rewindTo = index;
        int count = decisions[index].Packet + 1;
        rebuilding = new LocalDuel(setup, ChildProcessTracker.AddProcess,
            packets.GetRange(0, count).ToArray(), decisions.GetRange(0, index).ToArray());
        deadline = DateTime.UtcNow.AddSeconds(30);
        history = false;
        choosingDeck = false;
        status = "正在恢复到所选操作前…";
        rebuilding.Start();
    }

    private static void FinishRewind(Ocgcore core)
    {
        pending = decisions[rewindTo].Packet;
        packets.RemoveRange(pending + 1, packets.Count - pending - 1);
        decisions.RemoveRange(rewindTo, decisions.Count - rewindTo);
        LocalDuel previous = live;
        live = rebuilding;
        rebuilding = null;
        ended = false;
        previous.Dispose();
        ComboView.Restore(core, packets);
        status = "已回退，请重新选择。";
    }

    public static void OnDuelHidden()
    {
        if (Active())
            Close();
    }

    public static void Close()
    {
        if (rebuilding != null) rebuilding.Dispose();
        if (live != null) live.Dispose();
        rebuilding = live = null;
        setup = null;
        pending = -1;
        packets.Clear();
        decisions.Clear();
        status = null;
        history = false;
        ended = false;
    }

    internal static bool IsPrompt(byte message)
    {
        return (message >= 10 && message <= 26 && message != 17) || message == 132 ||
            (message >= 140 && message <= 143);
    }

    private static string Label(Ocgcore core, byte[] response)
    {
        string action;
        switch ((GameMessage)packets[pending][0])
        {
            case GameMessage.SelectIdleCmd:
                int code = response.Length >= 4 ? BitConverter.ToInt32(response, 0) & 0xffff : -1;
                switch (code)
                {
                    case 0: action = "通常召唤"; break;
                    case 1: action = "特殊召唤"; break;
                    case 2: action = "反转召唤或变更表示形式"; break;
                    case 3: case 4: action = "盖放"; break;
                    case 5: action = "发动效果"; break;
                    case 6: action = "进入战斗阶段"; break;
                    case 7: action = "进入结束阶段"; break;
                    default: action = "主要阶段操作"; break;
                }
                break;
            case GameMessage.SelectBattleCmd: action = "战斗阶段操作"; break;
            case GameMessage.SelectChain: action = "连锁选择"; break;
            case GameMessage.SelectEffectYn: case GameMessage.SelectYesNo: action = "确认效果"; break;
            case GameMessage.SelectPlace: case GameMessage.SelectDisfield: action = "选择区域"; break;
            case GameMessage.SelectPosition: action = "选择表示形式"; break;
            case GameMessage.SelectOption: action = "选择选项"; break;
            default: action = "选择卡片或效果参数"; break;
        }
        int since = decisions.Count == 0 ? 0 : decisions[decisions.Count - 1].Packet + 1;
        string names = HistoryCards.Describe(packets, pending, since, response);
        string label = "第 " + core.turns + " 回合 · " + action;
        return names.Length == 0 ? label : label + "  " + names;
    }

    private static bool MouseOverControls()
    {
        Vector3 point = Input.mousePosition;
        return mouseArea.Contains(new Vector2(point.x, Screen.height - point.y));
    }

    public static void FilterMouse()
    {
        if (!Active() || !MouseOverControls())
            return;
        Program.InputGetMouseButtonDown_0 = false;
        Program.InputGetMouseButtonUp_0 = false;
        Program.InputGetMouseButtonDown_1 = false;
        Program.InputGetMouseButtonUp_1 = false;
        Program.InputGetMouseButton_0 = false;
    }

    public static void OnGui()
    {
        mouseArea = new Rect();
        Program game = Program.I();
        if (game == null || game.menu == null || game.aiRoom == null || game.ocgcore == null)
            return;
        if (!Active() && !game.menu.isShowed && !(choosing && game.aiRoom.isShowed))
            return;
        var previous = GUI.skin;
        int oldDepth = GUI.depth;
        if (skin == null)
        {
            skin = UnityEngine.Object.Instantiate(previous);
            chineseFont = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Arial" }, 16);
            if (chineseFont != null)
                skin.font = chineseFont;
            skin.label.fontSize = skin.button.fontSize = skin.toggle.fontSize = 18;
            skin.label.wordWrap = true;
            historyRow = new GUIStyle(skin.button)
            {
                alignment = TextAnchor.MiddleLeft,
                wordWrap = true,
                richText = false,
                padding = new RectOffset(12, 12, 4, 4)
            };
        }
        GUI.skin = skin;
        GUI.depth = -100;
        try
        {
            if (Active()) DrawDuel(game);
            else if (game.menu.isShowed) DrawMenu(game);
            else DrawSetup();
        }
        finally
        {
            GUI.depth = oldDepth;
            GUI.skin = previous;
        }
    }

    private static void DrawMenu(Program game)
    {
        mouseArea = new Rect(Screen.width - 186, 18, 166, 40);
        if (GUI.Button(mouseArea, "combo推导"))
        {
            choosing = true;
            LoadDecks();
            status = null;
            game.shiftToServant(game.aiRoom);
        }
    }

    private static void LoadDecks()
    {
        var names = new List<string>();
        foreach (string path in Directory.GetFiles("deck", "*.ydk"))
        {
            if (new FileInfo(path).Length > 0)
                names.Add(Path.GetFileNameWithoutExtension(path));
        }
        names.Sort(StringComparer.CurrentCultureIgnoreCase);
        decks = names.ToArray();
        string current = Config.Get("deckInUse", string.Empty);
        selectedDeck = names.Contains(current) ? current : null;
    }

    private static void DrawSetup()
    {
        float width = Mathf.Min(382, Screen.width - 24);
        float height = choosingDeck ? 398 : (status == null ? 156 : 208);
        mouseArea = new Rect(Screen.width - width - 20, 18, width, Mathf.Min(height, Screen.height - 30));
        GUILayout.BeginArea(mouseArea, GUI.skin.box);
        GUILayout.Label("combo推导");
        GUILayout.Label("在人机窗口选择对手，然后点击开始游戏。");
        GUI.enabled = live == null;
        first = GUILayout.Toggle(first, "己方先攻（取消勾选则后攻）");
        if (GUILayout.Button(selectedDeck == null ? "选择卡组" : "卡组  ·  " + selectedDeck))
        {
            choosingDeck = !choosingDeck;
            deckScroll = Vector2.zero;
        }
        if (choosingDeck)
        {
            deckScroll = GUILayout.BeginScrollView(deckScroll);
            foreach (string name in decks)
            {
                if (GUILayout.Button(name))
                {
                    selectedDeck = name;
                    choosingDeck = false;
                    status = null;
                }
            }
            GUILayout.EndScrollView();
        }
        GUI.enabled = true;
        if (status != null) GUILayout.Label(status);
        GUILayout.EndArea();
    }

    private static void DrawDuel(Program game)
    {
        float width = Mathf.Min(460f, Screen.width - 24f);
        float height = history ? Mathf.Min(350, Screen.height - 24) : (status == null ? 48f : 86f);
        mouseArea = new Rect((Screen.width - width) / 2, 12, width, height);
        GUILayout.BeginArea(mouseArea, GUI.skin.box);
        GUILayout.BeginHorizontal();
        GUILayout.Label("combo推导", GUILayout.Width(110));
        GUI.enabled = rebuilding == null && decisions.Exists(d => d.Label != null);
        if (GUILayout.Button("回退  Ctrl+Z")) Undo();
        if (GUILayout.Button(history ? "收起历史" : "操作历史"))
        {
            history = !history;
            scroll = Vector2.zero;
        }
        GUI.enabled = true;
        if (GUILayout.Button("退出", GUILayout.Width(54))) game.ocgcore.onExit();
        GUILayout.EndHorizontal();
        if (status != null) GUILayout.Label(status);
        if (history)
        {
            scroll = GUILayout.BeginScrollView(scroll);
            int number = decisions.FindAll(d => d.Label != null).Count;
            for (int i = decisions.Count - 1; i >= 0; --i)
            {
                if (decisions[i].Label != null && GUILayout.Button(number-- + ". " + decisions[i].Label, historyRow))
                    Rewind(i);
            }
            GUILayout.EndScrollView();
        }
        GUILayout.EndArea();
    }
}
