using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExileCore2;
using ExileCore2.Shared;
using ExileCore2.Shared.Enums;
using ExileCore2.Shared.Helpers;
using Stashie.Classes;
using static Stashie.StashieCore;

namespace Stashie.Compartments;

internal class ActionsHandler
{
    public static int GetIndexOfCurrentVisibleTab()
    {
        return Main.GameController.Game.IngameState.IngameUi.StashElement.IndexVisibleStash;
    }

    public static void CleanUp()
    {
        DebugWindow.LogMsg("Stashie: Done. Releasing modifier keys..");
        Input.KeyUp(Keys.LControlKey);
        Input.KeyUp(Keys.LShiftKey);
        Input.KeyUp(Keys.Left);
        Input.KeyUp(Keys.Right);
    }

    public static void HandleSwitchToTabEvent(object tab)
    {
        Func<SyncTask<bool>> task = null;
        switch (tab)
        {
            case int index:
                task = () => ActionCoRoutine.ProcessSwitchToTab(index);
                break;

            case string name:
                if (!RenamedAllStashNames.Contains(name))
                {
                    DebugWindow.LogMsg($"{Main.Name}: can't find tab with name '{name}'.");
                    break;
                }

                var tempIndex = RenamedAllStashNames.IndexOf(name);
                task = () => ActionCoRoutine.ProcessSwitchToTab(tempIndex);
                DebugWindow.LogMsg($"{Main.Name}: Switching to tab with index: {tempIndex} ('{name}').");
                break;

            default:
                DebugWindow.LogMsg("The received argument is not a string or an integer.");
                break;
        }

        if (task != null) TaskRunner.Run(task, CoroutineName);
    }

    public static async SyncTask<bool> SwitchToTab(int tabIndex)
    {
        Main.VisibleStashIndex = GetIndexOfCurrentVisibleTab();
        var travelDistance = Math.Abs(tabIndex - Main.VisibleStashIndex);
        if (travelDistance == 0)
            return true;

        await SwitchToTabViaArrowKeys(tabIndex);
        return true;
    }

    public static async SyncTask<bool> SwitchToTabViaArrowKeys(int tabIndex, int numberOfTries = 1)
    {
        if (numberOfTries >= 3) return true;

        var indexOfCurrentVisibleTab = GetIndexOfCurrentVisibleTab();
        var travelDistance = tabIndex - indexOfCurrentVisibleTab;
        var tabIsToTheLeft = travelDistance < 0;
        travelDistance = Math.Abs(travelDistance);

        if (tabIsToTheLeft)
            await PressKey(Keys.Left, travelDistance);
        else
            await PressKey(Keys.Right, travelDistance);

        await Delay();

        if (GetIndexOfCurrentVisibleTab() != tabIndex)
            await SwitchToTabViaArrowKeys(tabIndex, numberOfTries + 1);

        return true;
    }

    public static async SyncTask<bool> PressKey(Keys key, int repetitions = 1)
    {
        for (var i = 0; i < repetitions; i++)
        {
            Input.KeyDown(key);
            await Task.Delay(10);
            Input.KeyUp(key);
            await Task.Delay(10);
            await Task.Delay(Main.Settings.StashItemDelay);
        }

        return true;
    }

    public static async SyncTask<bool> Delay(int ms = 0)
    {
        await Task.Delay(Main.Settings.ExtraDelay.Value + ms);
        return true;
    }

    public static InventoryType GetTypeOfCurrentVisibleStash()
    {
        var stashPanelVisibleStash = Main.GameController.Game.IngameState.IngameUi?.StashElement?.VisibleStash;
        return stashPanelVisibleStash?.InvType ?? InventoryType.InvalidInventory;
    }

    public static async SyncTask<bool> StashItemsIncrementer()
    {
        await StashItems();
        return true;
    }

    public static async SyncTask<bool> StashItems()
    {
        Main.PublishEvent("stashie_start_drop_items", null);

        Main.VisibleStashIndex = GetIndexOfCurrentVisibleTab();
        if (Main.VisibleStashIndex < 0)
        {
            Main.LogMessage($"Stashie: VisibleStashIndex was invalid: {Main.VisibleStashIndex}, stopping.");
            return true;
        }

        var items = Main.DropItems;

        // If bulk stash is enabled, keep a single stack per stackable currency / fragment name:
        // ctrl+right clicking it stashes all stacks of that item at once.
        if (Main.Settings.EnableBulkStash)
            items = items
                .GroupBy(x => IsBulkStashable(x) ? x.ItemData.Name : null)
                .SelectMany(g => string.IsNullOrEmpty(g.Key) ? g : g.Take(1))
                .ToList();

        // Current tab first, then by tab; within a tab group shift items together and go column by column.
        var itemsSortedByStash = items
            .OrderBy(x => x.SkipSwitchTab || x.StashIndex == Main.VisibleStashIndex ? 0 : 1)
            .ThenBy(x => x.SkipSwitchTab || x.StashIndex == Main.VisibleStashIndex ? int.MaxValue : x.StashIndex)
            .ThenBy(x => x.ShiftForStashing)
            .ThenBy(x => x.inventoryPos.X)
            .ThenBy(x => x.inventoryPos.Y)
            .ToList();

        Input.KeyDown(Keys.LControlKey);
        await Delay();

        var shiftHeld = false;
        foreach (var stashResult in itemsSortedByStash)
        {
            //move to correct tab, never with shift held
            if (!stashResult.SkipSwitchTab && stashResult.StashIndex != GetIndexOfCurrentVisibleTab())
            {
                if (shiftHeld)
                {
                    Input.KeyUp(Keys.LShiftKey);
                    shiftHeld = false;
                    await Delay();
                }

                await SwitchToTab(stashResult.StashIndex);
            }

            // hold shift across consecutive shift items instead of pressing it per item
            if (stashResult.ShiftForStashing != shiftHeld)
            {
                if (stashResult.ShiftForStashing)
                    Input.KeyDown(Keys.LShiftKey);
                else
                    Input.KeyUp(Keys.LShiftKey);

                shiftHeld = stashResult.ShiftForStashing;
                await Delay();
            }

            await TaskUtils.CheckEveryFrameWithThrow(
                () => Main.GameController.IngameState.IngameUi.StashElement.VisibleStash != null,
                new CancellationTokenSource(Main.Settings.StashingCancelTimer.Value).Token);
            //maybe replace waittime with Setting option

            await TaskUtils.CheckEveryFrameWithThrow(
                () => GetTypeOfCurrentVisibleStash() != InventoryType.InvalidInventory,
                new CancellationTokenSource(Main.Settings.StashingCancelTimer.Value).Token);
            //maybe replace waittime with Setting option

            await StashItem(stashResult);

            Main.DebugTimer.Restart();
        }

        if (shiftHeld)
            Input.KeyUp(Keys.LShiftKey);

        return true;
    }

    private static bool IsBulkStashable(FilterResult stashResult)
    {
        return stashResult.ItemData.ClassName is "StackableCurrency" or "Fragment";
    }

    public static async SyncTask<bool> StashItem(FilterResult stashResult)
    {
        Input.SetCursorPos(stashResult.ClientRect.ClickRandom() + Main.ClickWindowOffset);
        await Task.Delay(Main.Settings.HoverItemDelay);

        // If bulk stash is enabled, ctrl+right click stackable currency and fragments to stash them in bulk
        Input.Click(Main.Settings.EnableBulkStash && IsBulkStashable(stashResult) ? MouseButtons.Right : MouseButtons.Left);

        await Task.Delay(Main.Settings.StashItemDelay);
        return true;
    }
}