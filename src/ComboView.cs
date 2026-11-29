using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using YGOSharp.OCGWrapper.Enums;

internal static class ComboView
{
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly FieldInfo queue = Field("Packages");
    private static readonly FieldInfo archive = Field("Packages_ALL");
    private static readonly FieldInfo index = Field("currentMessageIndex");
    private static readonly FieldInfo keys = Field("keys");
    private static readonly FieldInfo selectionHint = Field("ES_selectHint");
    private static readonly FieldInfo animationTime = Field("MessageBeginTime");
    private static readonly FieldInfo worldIndex = Field("theWorldIndex");
    private static readonly FieldInfo right = Field("right");
    private static readonly MethodInfo logicalize = Method("logicalizeMessage");
    private static readonly MethodInfo present = Method("practicalizeMessage");
    private static readonly MethodInfo clearResponse = Method("clearResponse");
    private static readonly MethodInfo resetAnimations = Method("specialLR");

    public static void Enqueue(Ocgcore core, byte[] message)
    {
        Package packet = PackageFrom(message);
        ((List<Package>)queue.GetValue(core)).Add(packet);
        ((List<Package>)archive.GetValue(core)).Add(packet);
    }

    public static int CurrentIndex(Ocgcore core)
    {
        return (int)index.GetValue(core);
    }

    public static void Restore(Ocgcore core, IList<byte[]> messages)
    {
        resetAnimations.Invoke(core, null);
        clearResponse.Invoke(core, null);
        core.RMSshow_clearYNF();
        core.destroy(core.waitObject, 0f, false, true);
        core.waitObject = null;
        ((List<Package>)queue.GetValue(core)).Clear();
        var branch = (List<Package>)archive.GetValue(core);
        branch.Clear();
        ((List<int>)keys.GetValue(core)).Clear();
        index.SetValue(core, -1);
        right.SetValue(core, false);
        worldIndex.SetValue(core, 0);
        foreach (gameCard card in core.cards)
        {
            card.hide();
            card.p.location = 0;
        }
        Program.I().book.clear();
        Program.I().cardDescription.clearAllLog();
        Ocgcore.inSkiping = true;
        try
        {
            for (int i = 0; i < messages.Count; ++i)
            {
                Package packet = PackageFrom(messages[i]);
                branch.Add(packet);
                core.currentMessage = (GameMessage)packet.Fuction;
                Apply(logicalize, core, packet);
                if (core.currentMessage == GameMessage.Start)
                    Apply(present, core, packet);
                else if (i < messages.Count - 1 && ComboMode.IsPrompt((byte)packet.Fuction))
                    selectionHint.SetValue(core, string.Empty);
            }
            core.realize(true);
            core.toNearest(true);
        }
        finally
        {
            Ocgcore.inSkiping = false;
            animationTime.SetValue(core, 0);
        }
        Apply(present, core, branch[branch.Count - 1]);
    }

    private static void Apply(MethodInfo method, Ocgcore core, Package packet)
    {
        try { method.Invoke(core, new object[] { packet }); }
        catch (TargetInvocationException error) { Debug.Log(error.InnerException ?? error); }
    }

    private static Package PackageFrom(byte[] message)
    {
        var payload = new byte[message.Length - 1];
        Buffer.BlockCopy(message, 1, payload, 0, payload.Length);
        return new Package { Fuction = message[0], Data = new BinaryMaster(payload) };
    }

    private static FieldInfo Field(string name) { return typeof(Ocgcore).GetField(name, PrivateInstance); }
    private static MethodInfo Method(string name) { return typeof(Ocgcore).GetMethod(name, PrivateInstance); }
}
