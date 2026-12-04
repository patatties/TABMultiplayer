using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Steamworks;

// Creates or updates the mod's Steam Workshop item for They Are Billions (app 644930) through the Steam client that is
// running and logged in on this PC, so no password is needed. The account must own the game.
//
//   WorkshopUpload --content <folder> [--item <id>] [--title <t>] [--description-file <f>] [--preview <png>]
//                  [--changenote <text>] [--visibility private|friends|public]
//
// Without --item a new item is created; its id is printed as "ITEM <id>". Visibility is only changed when given.
internal static class Program
{
    private const uint AppId = 644930;

    private static int Main(string[] args)
    {
        var a = ParseArgs(args);
        bool list = a.ContainsKey("list");
        if (list) return WithSteam(ListOwnItems);
        if (!a.TryGetValue("content", out string content) || !Directory.Exists(content))
        {
            Console.Error.WriteLine("--content <folder> is required and must exist.");
            return 2;
        }

        // SteamAPI.Init reads the app id from steam_appid.txt next to the exe.
        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
        File.WriteAllText(Path.Combine(exeDir, "steam_appid.txt"), AppId.ToString());
        if (!File.Exists(Path.Combine(exeDir, "steam_api64.dll")))
        {
            Console.Error.WriteLine("steam_api64.dll is missing next to the exe (copy it from the game folder).");
            return 2;
        }
        if (!SteamAPI.Init())
        {
            Console.Error.WriteLine("SteamAPI.Init failed: is Steam running and logged in with an account that owns They Are Billions?");
            return 3;
        }

        try
        {
            ulong item;
            if (a.TryGetValue("item", out string itemText) && !string.IsNullOrWhiteSpace(itemText))
            {
                item = ulong.Parse(itemText.Trim());
            }
            else
            {
                CreateItemResult_t created = Wait<CreateItemResult_t>(SteamUGC.CreateItem(new AppId_t(AppId), EWorkshopFileType.k_EWorkshopFileTypeCommunity));
                if (created.m_eResult != EResult.k_EResultOK)
                {
                    Console.Error.WriteLine("CreateItem failed: " + created.m_eResult);
                    return 4;
                }
                item = created.m_nPublishedFileId.m_PublishedFileId;
                Console.WriteLine("ITEM " + item);
                if (created.m_bUserNeedsToAcceptWorkshopLegalAgreement)
                    Console.WriteLine("NOTE: accept the Workshop legal agreement on the item's page, or it stays hidden.");
            }

            UGCUpdateHandle_t h = SteamUGC.StartItemUpdate(new AppId_t(AppId), new PublishedFileId_t(item));
            SteamUGC.SetItemContent(h, Path.GetFullPath(content));
            if (a.TryGetValue("title", out string title)) SteamUGC.SetItemTitle(h, title);
            if (a.TryGetValue("description-file", out string descFile)) SteamUGC.SetItemDescription(h, File.ReadAllText(descFile));
            if (a.TryGetValue("preview", out string preview)) SteamUGC.SetItemPreview(h, Path.GetFullPath(preview));
            if (a.TryGetValue("visibility", out string vis)) SteamUGC.SetItemVisibility(h, Visibility(vis));
            a.TryGetValue("changenote", out string note);

            SteamAPICall_t call = SteamUGC.SubmitItemUpdate(h, note ?? "");
            SubmitItemUpdateResult_t done = Wait<SubmitItemUpdateResult_t>(call, () =>
            {
                EItemUpdateStatus s = SteamUGC.GetItemUpdateProgress(h, out ulong sent, out ulong total);
                return s + (total > 0 ? " " + sent * 100 / total + "%" : "");
            });
            if (done.m_eResult != EResult.k_EResultOK)
            {
                Console.Error.WriteLine("SubmitItemUpdate failed: " + done.m_eResult);
                return 5;
            }
            if (done.m_bUserNeedsToAcceptWorkshopLegalAgreement)
                Console.WriteLine("NOTE: accept the Workshop legal agreement on the item's page, or it stays hidden.");
            Console.WriteLine("UPLOADED " + item + "  https://steamcommunity.com/sharedfiles/filedetails/?id=" + item);
            return 0;
        }
        finally
        {
            SteamAPI.Shutdown();
        }
    }

    // --list: the logged-in account and its own Workshop items for the game (to check before creating one).
    private static int WithSteam(Func<int> body)
    {
        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
        File.WriteAllText(Path.Combine(exeDir, "steam_appid.txt"), AppId.ToString());
        if (!SteamAPI.Init()) { Console.WriteLine("SteamAPI.Init failed: is Steam running and logged in?"); return 3; }
        try { return body(); }
        finally { SteamAPI.Shutdown(); }
    }

    private static int ListOwnItems()
    {
        CSteamID me = SteamUser.GetSteamID();
        Console.WriteLine("ACCOUNT " + SteamFriends.GetPersonaName());
        UGCQueryHandle_t q = SteamUGC.CreateQueryUserUGCRequest(me.GetAccountID(), EUserUGCList.k_EUserUGCList_Published,
            EUGCMatchingUGCType.k_EUGCMatchingUGCType_Items, EUserUGCListSortOrder.k_EUserUGCListSortOrder_CreationOrderDesc,
            new AppId_t(AppId), new AppId_t(AppId), 1);
        SteamUGCQueryCompleted_t r = Wait<SteamUGCQueryCompleted_t>(SteamUGC.SendQueryUGCRequest(q));
        Console.WriteLine("ITEMS " + r.m_unNumResultsReturned + " (" + r.m_eResult + ")");
        for (uint i = 0; i < r.m_unNumResultsReturned; i++)
            if (SteamUGC.GetQueryUGCResult(q, i, out SteamUGCDetails_t d))
                Console.WriteLine("ITEM " + d.m_nPublishedFileId.m_PublishedFileId + " | " + d.m_rgchTitle + " | visibility " + d.m_eVisibility);
        SteamUGC.ReleaseQueryUGCRequest(q);
        return 0;
    }

    private static ERemoteStoragePublishedFileVisibility Visibility(string v)
    {
        switch ((v ?? "").Trim().ToLowerInvariant())
        {
            case "public": return ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityPublic;
            case "friends": return ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityFriendsOnly;
            case "private": return ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityPrivate;
            default: throw new ArgumentException("visibility must be private, friends or public");
        }
    }

    // Runs Steam callbacks until the call completes (at most 10 minutes), printing progress now and then.
    private static T Wait<T>(SteamAPICall_t call, Func<string> progress = null)
    {
        T result = default(T);
        bool finished = false, ioFailure = false;
        var cr = CallResult<T>.Create((r, failure) => { result = r; ioFailure = failure; finished = true; });
        cr.Set(call);
        DateTime until = DateTime.UtcNow.AddMinutes(10), nextPrint = DateTime.UtcNow;
        while (!finished)
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("Steam did not answer within 10 minutes");
            SteamAPI.RunCallbacks();
            if (progress != null && DateTime.UtcNow >= nextPrint)
            {
                Console.WriteLine("  " + progress());
                nextPrint = DateTime.UtcNow.AddSeconds(2);
            }
            Thread.Sleep(50);
        }
        if (ioFailure) throw new IOException("Steam reported an IO failure for " + typeof(T).Name);
        return result;
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            string key = args[i].Substring(2);
            d[key] = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "";
        }
        return d;
    }
}
