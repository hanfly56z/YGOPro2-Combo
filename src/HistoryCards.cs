using System;
using System.Collections.Generic;
using YGOSharp;
using YGOSharp.OCGWrapper.Enums;

internal static class HistoryCards
{
    public static string Describe(IList<byte[]> packets, int index, int since, byte[] response)
    {
        byte[] prompt = packets[index];
        int choice = ReadInt(response, 0, -1);
        var names = new List<string>();
        switch ((GameMessage)prompt[0])
        {
            case GameMessage.SelectIdleCmd:
                AddCommand(names, prompt, choice, 6, false);
                break;
            case GameMessage.SelectBattleCmd:
                AddCommand(names, prompt, choice, 2, true);
                break;
            case GameMessage.SelectEffectYn:
            case GameMessage.SelectPosition:
                Add(names, ReadInt(prompt, 2));
                break;
            case GameMessage.SelectYesNo:
                AddDescription(names, ReadInt(prompt, 2));
                break;
            case GameMessage.SelectOption:
                if (choice >= 0 && choice < CountAt(prompt, 2, 4))
                    AddDescription(names, ReadInt(prompt, 3 + choice * 4));
                break;
            case GameMessage.SelectChain:
                if (choice >= 0 && prompt.Length >= 12 && choice < prompt[2] && choice < (prompt.Length - 12) / 14)
                    Add(names, ReadInt(prompt, 14 + choice * 14) % 1000000000);
                break;
            case GameMessage.SelectPlace:
                Add(names, PlaceHint(packets, index, since));
                break;
            case GameMessage.SelectCard:
            case GameMessage.SelectTribute:
                AddSelected(names, prompt, response, 5, 8, 1);
                break;
            case GameMessage.SelectUnselect:
                AddUnselected(names, prompt, response);
                break;
            case GameMessage.SelectSum:
                AddSum(names, prompt, response);
                break;
            case GameMessage.SelectCounter:
                AddCounters(names, prompt, response);
                break;
            case GameMessage.SortCard:
            case GameMessage.SortChain:
                AddSorted(names, prompt, response);
                break;
            case GameMessage.AnnounceCard:
                Add(names, choice);
                break;
        }
        return string.Join("、", names.ToArray());
    }

    private static void AddCommand(List<string> names, byte[] prompt, int choice, int groups, bool battle)
    {
        int group = choice & 0xffff;
        if (choice < 0 || group >= groups)
            return;
        int offset = 2;
        for (int i = 0; i <= group; ++i)
        {
            // Each group has its own card indices. Effect entries also carry a description.
            int stride = battle ? (i == 0 ? 11 : 8) : (i == 5 ? 11 : 7);
            if (i == group)
                Add(names, CodeAt(prompt, offset, stride, choice >> 16));
            else
                offset += 1 + CountAt(prompt, offset, stride) * stride;
        }
    }

    private static int PlaceHint(IList<byte[]> packets, int index, int since)
    {
        // The engine sends a card code in the select hint for a card's placement prompt.
        for (int i = index - 1; i >= since; --i)
        {
            byte[] message = packets[i];
            if (message[0] == (byte)GameMessage.Hint && message.Length == 7)
                return message[1] == 3 ? ReadInt(message, 3) : 0;
        }
        return 0;
    }

    private static void AddSelected(List<string> names, byte[] prompt, byte[] response, int offset, int stride, int start)
    {
        if (response.Length == 0 || response[0] != response.Length - 1)
            return;
        for (int i = start; i < response.Length; ++i)
            Add(names, CodeAt(prompt, offset, stride, response[i]));
    }

    private static void AddUnselected(List<string> names, byte[] prompt, byte[] response)
    {
        if (response.Length != 2 || response[0] != 1)
            return;
        int available = CountAt(prompt, 6, 8);
        int selected = response[1];
        int code = selected < available ? CodeAt(prompt, 6, 8, selected) :
            CodeAt(prompt, 7 + available * 8, 8, selected - available);
        Add(names, code);
    }

    private static void AddSum(List<string> names, byte[] prompt, byte[] response)
    {
        if (response.Length == 0 || response[0] != response.Length - 1)
            return;
        int mandatory = CountAt(prompt, 9, 11);
        for (int i = 0; i < mandatory && i < response[0]; ++i)
            Add(names, CodeAt(prompt, 9, 11, i));
        AddSelected(names, prompt, response, 10 + mandatory * 11, 11, 1 + mandatory);
    }

    private static void AddCounters(List<string> names, byte[] prompt, byte[] response)
    {
        bool smallCounts = (prompt.Length - 6) % 8 == 0;
        int offset = smallCounts ? 5 : 6;
        int stride = smallCounts ? 8 : 9;
        int count = CountAt(prompt, offset, stride);
        if (response.Length != count * 2)
            return;
        for (int i = 0; i < count; ++i)
        {
            if (BitConverter.ToUInt16(response, i * 2) != 0)
                Add(names, CodeAt(prompt, offset, stride, i));
        }
    }

    private static void AddSorted(List<string> names, byte[] prompt, byte[] response)
    {
        int count = CountAt(prompt, 2, 7);
        if (response.Length != count)
            return;
        var ordered = new int[count];
        for (int i = 0; i < count; ++i)
        {
            if (response[i] >= count)
                return;
            ordered[response[i]] = CodeAt(prompt, 2, 7, i);
        }
        foreach (int code in ordered)
            Add(names, code);
    }

    private static int CodeAt(byte[] data, int offset, int stride, int index)
    {
        return index >= 0 && index < CountAt(data, offset, stride)
            ? ReadInt(data, offset + 1 + index * stride) : 0;
    }

    private static int CountAt(byte[] data, int offset, int stride)
    {
        if (offset >= data.Length || data[offset] > (data.Length - offset - 1) / stride)
            return 0;
        return data[offset];
    }

    private static int ReadInt(byte[] prompt, int offset, int missing = 0)
    {
        return offset <= prompt.Length - 4 ? BitConverter.ToInt32(prompt, offset) : missing;
    }

    private static void AddDescription(List<string> names, int description)
    {
        if (description >= 10000)
            Add(names, description >> 4);
    }

    private static void Add(List<string> names, int code)
    {
        Card card = code > 0 ? Card.Get(code) : null;
        if (card != null && !string.IsNullOrEmpty(card.Name))
            names.Add("「" + card.Name + "」");
    }
}
