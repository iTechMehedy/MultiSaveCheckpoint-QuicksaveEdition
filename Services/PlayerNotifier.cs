using System;
using StardewValley;

namespace MultiSaveCheckpointQuickSaveEdition.Services;

internal sealed class PlayerNotifier
{
    private readonly Func<bool> shouldShowHudMessages;
    private readonly Func<string, string> translate;

    public PlayerNotifier(Func<bool> shouldShowHudMessages, Func<string, string> translate)
    {
        this.shouldShowHudMessages = shouldShowHudMessages;
        this.translate = translate;
    }

    public void Show(string translationKey)
    {
        this.Push(translationKey, HUDMessage.newQuest_type);
    }

    public void Warn(string translationKey)
    {
        this.Push(translationKey, HUDMessage.error_type);
    }

    private void Push(string translationKey, int messageType)
    {
        if (!this.shouldShowHudMessages())
            return;

        Game1.addHUDMessage(new HUDMessage(this.translate(translationKey), messageType));
    }
}
