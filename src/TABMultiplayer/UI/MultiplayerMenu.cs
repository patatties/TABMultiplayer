using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using DXVision;
using DXVision.GUI;
using HarmonyLib;
using TABMultiplayer.Net;
using ZX;
using ZX.GUI;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// The multiplayer screen, opened from "Multiplayer" in the main menu (below "Survival Game"). Built from the
    /// game's own widgets, like TABModLoader's Mod Manager: a tabbed window with
    ///  - Find game: lobbies found on the LAN (Steam lobbies later), Refresh, Join, and connect by IP address and port;
    ///  - Host game: your name, port, LAN/internet or this PC only, Create lobby;
    ///  - Lobby: 4 player slots (name, colour, team, ready; the host opens/closes/kicks), the save game (host chooses),
    ///    chat, Ready / Start, Leave.
    /// All objects are created once; Refresh() updates texts and visibility from Session (Session.Changed).
    /// The window closes by itself when the game starts.
    /// </summary>
    internal static class MultiplayerMenu
    {
        private const int PageFind = 0, PageHost = 1, PageLobby = 2;

        private static ZXWindowTab _window;
        private static Session.Phase _lastPhase = Session.Phase.Idle;
        private static float U => DXScene.ScreenVirtualUnit;

        // Find
        private static DXListView _games;
        /// <summary>One row of the game list: a LAN lobby or a Steam lobby.</summary>
        private sealed class Entry
        {
            public LanDiscovery.Game Lan;
            public SteamNet.Found Steam;
            public string Name => Lan?.Name ?? Steam.Name;
            public bool Locked => Lan?.Locked ?? Steam.Locked;
            public bool SameBuild => Lan?.SameBuild ?? Steam.SameBuild;
            public bool Joinable => Lan?.Joinable ?? Steam.Joinable;
            public string Build => Lan?.Build ?? Steam.Build;
            public string Players => Lan != null ? Lan.Players + "/" + Lan.MaxPlayers : Steam.Players + "/" + Steam.MaxPlayers;
            public string Save => Lan?.Save ?? Steam.Save;
            public string Where => Lan != null ? "LAN " + Lan.Address : Steam.Friend ? "Steam (friend)" : "Steam";
        }

        private static List<Entry> _found = new List<Entry>();
        private static List<LanDiscovery.Game> _lanResult;
        private static List<SteamNet.Found> _steamResult;
        private static DXTextObject _findStatus;
        private static TextField _ipField, _portField, _joinPasswordField;
        private static bool _searching;
        private static string _statusBeforeSearch = ""; // e.g. why we left the lobby, kept in front of the search result

        // Host
        private static TextField _nameField, _hostPortField, _hostPasswordField;
        private static ZXButtonScreen _scopeButton, _steamButton, _inviteButton;
        private static bool _hostOnNetwork = true;
        private static SteamNet.LobbyKind _steamKind = SteamNet.LobbyKind.FriendsOnly;

        // Lobby
        private static DXTextObject _lobbyTitle, _lobbyStatus, _saveText, _mapDetails, _teamHeader, _modeLabel;
        private static ZXButtonScreen _modeButton;
        private static readonly DXTextObject[] _slotName = new DXTextObject[4], _slotReady = new DXTextObject[4];
        private static readonly ZXButtonScreen[] _slotColor = new ZXButtonScreen[4], _slotTeam = new ZXButtonScreen[4], _slotAction = new ZXButtonScreen[4];
        private static DXListView _saves;
        private static List<string> _saveNames = new List<string>();
        private static readonly DXTextObject[] _optionDesc = new DXTextObject[8]; // per option row: what the choice means
        private static ZXButtonScreen _newMapButton, _themeButton, _durationButton, _infectedButton, _sizeButton, _lobbyResourcesButton, _lobbyDebugButton;
        private static readonly DXTextObject[] _mapRowLabels = new DXTextObject[4];
        private static readonly DXTextObject[] _chatLines = new DXTextObject[4];
        private static TextField _chatField;
        private static ZXButtonScreen _readyStartButton, _leaveButton;

        // ================= main menu button =================

        [HarmonyPatch(typeof(ZXSystem_StartScreen), nameof(ZXSystem_StartScreen.OnLoad))]
        private static class MainMenuPatch
        {
            private static readonly AccessTools.FieldRef<ZXSystem_StartScreen, DXGridLayout> Menu =
                AccessTools.FieldRefAccess<ZXSystem_StartScreen, DXGridLayout>("_OMainGameMenu");

            [HarmonyPostfix]
            private static void Postfix(ZXSystem_StartScreen __instance)
            {
                try
                {
                    var button = new ZXButtonLink("Multiplayer");
                    if (__instance._ButtonContinue != null) button.TextRenderer = __instance._ButtonContinue.TextRenderer; // same size as the other entries
                    button.Activated += _ => Show();
                    // The normal main menu is a list per category (Main: New Game, Continue, -, Options, Mods, More, -, Exit);
                    // UpdateMenu rebuilds the grid from it. Put Multiplayer right after Continue, like AoE2's main menu.
                    var categories = __instance._MenuCategories;
                    if (categories != null && categories.TryGetValue(ZXSystem_StartScreen.TMenuCategory.Main, out var main))
                    {
                        int index = main.IndexOf(__instance._ButtonContinue);
                        main.Insert(index >= 0 ? index + 1 : Math.Min(1, main.Count), button);
                        __instance.UpdateMenu(ZXSystem_StartScreen.TMenuCategory.Main);
                        return;
                    }
                    // Editor builds show one flat menu: add it at the end.
                    Menu(__instance)?.AddRow(button);
                }
                catch (Exception ex)
                {
                    Log.Error("UI: could not add the Multiplayer button to the main menu", ex);
                }
            }
        }

        // ================= window =================

        public static void Show()
        {
            if (_window != null) return;
            try
            {
                _window = new ZXWindowTab("Multiplayer");
                _window.Center = DXScene.Current.RootObject.Center;
                CreateFindPage(_window.AddPage("Find game").Panel);
                CreateHostPage(_window.AddPage("Host game").Panel);
                CreateLobbyPage(_window.AddPage("Lobby").Panel);
                _window.AddButton(ZXWindow.TButtonPosition.Left, "Close", null, DXKeys.Escape, -120).Activated += _ => Close(leave: true);
                _lastPhase = Session.Current;
                Session.Changed += Refresh;
                _window.Show(null, ZXWindowAnimationType.Blend);
                Refresh();
                if (Session.Current == Session.Phase.Idle) Search();
                Log.Info("UI: multiplayer screen opened");
            }
            catch (Exception ex)
            {
                Log.Error("UI: could not open the multiplayer screen", ex);
                _window = null;
            }
        }

        private static void Close(bool leave)
        {
            if (_window == null) return;
            Session.Changed -= Refresh;
            TextField.ClearFocus();
            if (leave && (Session.Current == Session.Phase.Lobby || Session.Current == Session.Phase.Connecting)) Session.Leave("closed the multiplayer screen");
            ZXWindowTab w = _window;
            _window = null;
            try { w.Hide(null); } catch (Exception ex) { Log.Error("UI: closing failed", ex); }
        }

        private static void SelectPage(int page)
        {
            try { if (_window.TabControl.SelectedIndex != page) _window.TabControl.SelectedIndex = page; }
            catch (Exception ex) { Log.Error("UI: page switch failed", ex); }
        }

        // ================= building blocks =================

        private static DXTextObject Label(DXObject parent, float x, float y, float w, string text, bool title = false, ContentAlignment align = ContentAlignment.MiddleLeft)
        {
            var t = new DXTextObject
            {
                TextRenderer = (title ? TextTemplates.Interface.get_TitleSmall() : TextTemplates.Interface.get_NormalBig()).GetNewStyle(null, align),
                Text = text,
                Clip = true,
                // Labels take no clicks: an empty one lay over the middle of the Map and Size buttons, so those buttons
                // only reacted at their top and bottom edge (user, 2026-12-02).
                MouseClickInteractionEnabled = false,
            };
            t.Width = w;
            t.SetHeightAutomatically();
            t.Location = new PointF(x, y);
            parent.AddObject(t);
            return t;
        }

        private static ZXButtonScreen Button(DXObject parent, float x, float y, float w, string text, Action onClick)
        {
            var b = new ZXButtonScreen(text)
            {
                TextRenderer = TextTemplates.Interface.get_ButtonGreen(),
                Height = U * 22f,
                Width = w,
            };
            b.Update();
            b.Location = new PointF(x, y);
            parent.AddObject(b);
            b.Activated += _ =>
            {
                try { onClick(); }
                catch (Exception ex) { Log.Error("UI: button '" + text + "' failed", ex); }
            };
            return b;
        }

        private static TextField Field(DXObject parent, float x, float y, float w, string value, string placeholder)
        {
            var f = new TextField(w, U * 22f, value, placeholder);
            f.Object.Location = new PointF(x, y);
            parent.AddObject(f.Object);
            return f;
        }

        private static void SetText(ZXButtonScreen b, string text)
        {
            if (b.Text == text) return;
            b.Text = text;
            b.Update();
        }

        private static DXListView List(DXObject parent, float x, float y, float w, float h, params (string Title, float Width)[] columns)
        {
            var list = new DXListView
            {
                Size = new SizeF(w, h),
                Location = new PointF(x, y),
                Border = ZXPalette.ShaderBorderControlFine,
                ColumnsRowVisible = true,
                ColumnsRowHeight = U * 26f,
            };
            list.GridRows.DefaultRowHeight = U * 22f;
            list.GridRows.DefaultRowFitToContent = false;
            list.GridRows.DefaultColFitToContent = false;
            list.GridCols.DefaultRowHeight = U * 26f;
            list.OSelector.Image = DXImage.FromColor(ZXPalette.ColorBackgroundControlSelected);
            list.OIluminator.Image = DXImage.FromColor(ZXPalette.ColorBackgroundControlIlluminated);
            list.OSelector.BlendMode = DXObject.TBlendMode.Add;
            list.OIluminator.BlendMode = DXObject.TBlendMode.Add;
            ZXPalette.SetScrollbarStyle(list.VerticalScrollbar);
            foreach (var (title, width) in columns)
            {
                list.AddColumn(TextTemplates.Interface.get_TitleSmall().CreateObject(title, ContentAlignment.MiddleLeft));
                list.Cols.Last().Width = width;
                list.Cols.Last().Align = DXGridLayout.TAlignment.Fill;
                list.ColsInHeader.Last().Width = width;
            }
            parent.AddObject(list);
            return list;
        }

        private static DXTextObject Cell(string text, Color? color = null)
        {
            var t = new DXTextObject
            {
                TextRenderer = TextTemplates.Interface.get_NormalBig().GetNewStyle(null, ContentAlignment.MiddleLeft),
                Text = text,
                Clip = true,
            };
            if (color.HasValue) t.ColorHue = color.Value;
            t.SetHeightAutomatically();
            return t;
        }

        internal static string PlayerName()
        {
            if (_nameField != null && _nameField.Value.Trim().Length > 0) return _nameField.Value.Trim();
            try { return Steamworks.SteamFriends.GetPersonaName(); }
            catch { return Environment.UserName; }
        }

        private static int ParsePort(TextField f) =>
            int.TryParse(f.Value.Trim(), out int p) && p > 0 && p < 65536 ? p : Session.DefaultPort;

        // ================= Find game =================

        private static void CreateFindPage(DXScrollablePanel panel)
        {
            DXObject c = panel.Content;
            float w = panel.ContentWidth, y = U * 5f;
            Label(c, 0, y, w, "Games on your network", title: true);
            Label(c, 0, y + U * 4f, w, "Your mod: " + BuildInfo.Display(), align: ContentAlignment.MiddleRight).ColorHue = Color.LightGray;
            y += U * 30f;
            float listH = panel.Height - U * 175f;
            _games = List(c, 0, y, w, listH, ("Name", 34f), ("Players", 12f), ("Save / map", 26f), ("Where", 14f), ("Version", 14f));
            _games.RowActivated += _ => JoinSelected();
            y += listH + U * 8f;
            Button(c, 0, y, U * 120f, "Refresh", Search);
            Button(c, U * 130f, y, U * 120f, "Join", JoinSelected);
            _findStatus = Label(c, U * 260f, y, w - U * 260f, "");
            y += U * 40f;
            Label(c, 0, y, w, "Connect directly (IP address and port)", title: true);
            y += U * 30f;
            _ipField = Field(c, 0, y, U * 220f, "", "IP address, e.g. 192.168.1.20");
            _ipField.Allowed = ch => char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' || ch == ':';
            _portField = Field(c, U * 230f, y, U * 80f, Session.DefaultPort.ToString(), "port");
            _portField.Allowed = char.IsDigit;
            _portField.MaxLength = 5;
            _ipField.Submitted += _ => ConnectDirect();
            _portField.Submitted += _ => ConnectDirect();
            Button(c, U * 320f, y, U * 120f, "Connect", ConnectDirect);
            y += U * 30f;
            Label(c, 0, y + U * 2f, U * 220f, "Password (if the game has one)");
            _joinPasswordField = Field(c, U * 230f, y, U * 210f, "", "password");
            _joinPasswordField.MaxLength = 32;
            _joinPasswordField.Masked = true;
            _joinPasswordField.Submitted += _ => ConnectDirect();
        }

        /// <summary>LAN and Steam searches run at the same time; the list fills when both answered.</summary>
        private static void Search()
        {
            if (_searching) return;
            _searching = true;
            _lanResult = null;
            _steamResult = SteamNet.Ready ? null : new List<SteamNet.Found>();
            _findStatus.Text = SteamNet.Ready ? "Searching the network and Steam..." : "Searching the network...";
            LanDiscovery.SearchAsync(games => { _lanResult = games; FillGames(); });
            if (SteamNet.Ready) SteamNet.Search(lobbies => { _steamResult = lobbies; FillGames(); });
        }

        private static void FillGames()
        {
            if (_lanResult == null || _steamResult == null) return;
            _searching = false;
            _found = _steamResult.Select(s => new Entry { Steam = s }).Concat(_lanResult.Select(g => new Entry { Lan = g })).ToList();
            if (_window == null) return;
            _games.DeleteAllRows();
            foreach (Entry e in _found)
            {
                Color color = e.Joinable ? Color.White : Color.Gray;
                _games.AddRow(Cell(e.Name + (e.Locked ? " [password]" : ""), color), Cell(e.Players, color), Cell(e.Save, color),
                    Cell(e.Where, color), Cell(e.SameBuild ? "OK" : "other build", e.SameBuild ? Color.LightGreen : Color.Salmon));
            }
            _games.Update();
            if (_found.Count > 0) _games.SelectedIndex = 0;
            _findStatus.Text = _statusBeforeSearch + (_found.Count == 0 ? "No games found. Host one, or connect by IP address." : _found.Count + " game(s) found.");
            _statusBeforeSearch = "";
        }

        private static void JoinSelected()
        {
            int i = _games.SelectedIndex;
            if (i < 0 || i >= _found.Count) { _findStatus.Text = "Select a game first."; return; }
            Entry e = _found[i];
            if (!e.SameBuild) { _findStatus.Text = "That game runs another build of TAB Multiplayer (" + e.Build + ")."; return; }
            if (!e.Joinable) { _findStatus.Text = "That game is full or has started."; return; }
            if (e.Locked && _joinPasswordField.Value.Length == 0) { _findStatus.Text = "That game has a password: type it in the Password field first."; return; }
            if (e.Steam != null) SteamNet.JoinLobby(e.Steam.Lobby, PlayerName(), _joinPasswordField.Value);
            else Session.Join(PlayerName(), e.Lan.Address, e.Lan.TcpPort, _joinPasswordField.Value);
        }

        private static void ConnectDirect()
        {
            string address = _ipField.Value.Trim();
            int port = ParsePort(_portField);
            int colon = address.LastIndexOf(':');
            if (colon > 0 && int.TryParse(address.Substring(colon + 1), out int p)) { port = p; address = address.Substring(0, colon); }
            if (address.Length == 0) { _findStatus.Text = "Type an IP address first."; return; }
            TextField.ClearFocus();
            Session.Join(PlayerName(), address, port, _joinPasswordField.Value);
        }

        // ================= Host game =================

        private static ZXButtonScreen _resourcesButton, _debugButton;
        private static int _resourceChoice;   // index in ResourceBoost.Choices (x1 by default)
        private static bool _debugLogs;       // off by default: the least load (user, 2026-12-01)

        private static void CreateHostPage(DXScrollablePanel panel)
        {
            DXObject c = panel.Content;
            float w = panel.ContentWidth, y = U * 5f;
            Label(c, 0, y, w, "Host a game", title: true);
            Label(c, 0, y + U * 4f, w, "Your mod: " + BuildInfo.Display(), align: ContentAlignment.MiddleRight).ColorHue = Color.LightGray;
            y += U * 35f;
            Label(c, 0, y + U * 2f, U * 150f, "Your name");
            _nameField = Field(c, U * 160f, y, U * 250f, PlayerName(), "name");
            _nameField.MaxLength = 24;
            y += U * 32f;
            Label(c, 0, y + U * 2f, U * 150f, "Port (TCP)");
            _hostPortField = Field(c, U * 160f, y, U * 80f, Session.DefaultPort.ToString(), "port");
            _hostPortField.Allowed = char.IsDigit;
            _hostPortField.MaxLength = 5;
            y += U * 32f;
            Label(c, 0, y + U * 2f, U * 150f, "Who can join");
            _scopeButton = Button(c, U * 160f, y, U * 250f, "", () => { _hostOnNetwork = !_hostOnNetwork; Refresh(); });
            y += U * 32f;
            Label(c, 0, y + U * 2f, U * 150f, "Password");
            _hostPasswordField = Field(c, U * 160f, y, U * 250f, "", "optional: leave empty for an open game");
            _hostPasswordField.MaxLength = 32;
            _hostPasswordField.Masked = true;
            y += U * 32f;
            Label(c, 0, y + U * 2f, U * 150f, "Steam lobby");
            _steamButton = Button(c, U * 160f, y, U * 250f, "", () =>
            {
                _steamKind = _steamKind == SteamNet.LobbyKind.Off ? SteamNet.LobbyKind.FriendsOnly
                    : _steamKind == SteamNet.LobbyKind.FriendsOnly ? SteamNet.LobbyKind.Public : SteamNet.LobbyKind.Off;
                Refresh();
            });
            y += U * 32f;
            // Game options of the host (also while the lobby is open): resources and debug logs.
            Label(c, 0, y + U * 2f, U * 150f, "Resources");
            _resourcesButton = Button(c, U * 160f, y, U * 250f, "", () =>
            {
                _resourceChoice = (_resourceChoice + 1) % Settlements.ResourceBoost.Choices.Length;
                Session.SetGameOptions(Settlements.ResourceBoost.Choices[_resourceChoice], _debugLogs);
                Refresh();
            });
            y += U * 32f;
            Label(c, 0, y + U * 2f, U * 150f, "Debug logs");
            _debugButton = Button(c, U * 160f, y, U * 250f, "", () =>
            {
                _debugLogs = !_debugLogs;
                Session.SetGameOptions(Settlements.ResourceBoost.Choices[_resourceChoice], _debugLogs);
                Refresh();
            });
            y += U * 40f;
            Label(c, 0, y, w,
                "LAN / internet: players on your network find the game under Find game. Over the internet they connect to your\n" +
                "public IP address; forward the TCP port on your router. Windows may ask once to allow the game through the firewall.\n" +
                "This PC only: for testing with several game windows on one computer.");
            y += U * 75f;
            Button(c, 0, y, U * 160f, "Create lobby", () =>
            {
                TextField.ClearFocus();
                Session.SetGameOptions(Settlements.ResourceBoost.Choices[_resourceChoice], _debugLogs);
                if (Session.Host(PlayerName(), ParsePort(_hostPortField), _hostOnNetwork, _hostPasswordField.Value))
                {
                    SteamNet.HostLobby(SteamNet.Ready ? _steamKind : SteamNet.LobbyKind.Off);
                    Session.SetNewMap(Session.MapSettings); // a game normally starts on a new map; a save is one click away
                }
            });
        }

        // ================= Lobby =================

        private static void CreateLobbyPage(DXScrollablePanel panel)
        {
            DXObject c = panel.Content;
            float w = panel.ContentWidth, y = U * 5f;
            _lobbyTitle = Label(c, 0, y, w, "Not in a lobby", title: true);
            y += U * 32f;
            // Columns as fractions of the page width: # | player | colour | team | ready | host action
            float cNum = 0, cName = w * 0.05f, cColor = w * 0.40f, cTeam = w * 0.56f, cReady = w * 0.70f, cAction = w * 0.82f;
            Label(c, cNum, y, w * 0.05f, "#");
            Label(c, cName, y, w * 0.34f, "Player");
            Label(c, cColor, y, w * 0.15f, "Colour");
            _teamHeader = Label(c, cTeam, y, w * 0.13f, "Settlement");
            Label(c, cReady, y, w * 0.11f, "Ready");
            y += U * 26f;
            for (int i = 0; i < 4; i++)
            {
                int slot = i + 1;
                Label(c, cNum, y + U * 2f, w * 0.05f, slot.ToString());
                _slotName[i] = Label(c, cName, y + U * 2f, w * 0.34f, "");
                _slotColor[i] = Button(c, cColor, y, w * 0.15f, "", () => CycleColor(slot));
                _slotTeam[i] = Button(c, cTeam, y, w * 0.13f, "", () => CycleTeam(slot));
                _slotReady[i] = Label(c, cReady, y + U * 2f, w * 0.11f, "");
                _slotAction[i] = Button(c, cAction, y, w * 0.18f, "", () => SlotAction(slot));
                y += U * 28f;
            }
            y += U * 6f;
            float half = w * 0.66f - U * 5f; // options and their descriptions; the map preview and chat get the rest
            float bottom = panel.Height - U * 32f;
            // Game options as rows: a label and one wide button each (user, 2026-12-01: the squeezed buttons were unreadable).
            // The host clicks them; clients see the same rows without the ">" and can't change them.
            // Behind each button a short description of the current choice (user, 2026-12-02: a name alone says too little).
            float row = U * 25f, lx = 0f, lw = half * 0.16f, bx = half * 0.17f, bw = half * 0.30f, y0 = y;
            float dx = bx + bw + U * 6f, dw = half - dx;
            DXTextObject RowLabel(int r, string text)
            {
                var d = new DXTextObject
                {
                    TextRenderer = TextTemplates.Interface.get_Normal().GetNewStyle(null, ContentAlignment.MiddleLeft),
                    Text = " ",
                    Clip = true,
                    MouseClickInteractionEnabled = false,
                    ColorHue = Color.FromArgb(255, 200, 200, 180),
                };
                d.Size = new SizeF(dw, row - U * 1f);
                d.Location = new PointF(dx, y0 + r * row);
                c.AddObject(d);
                _optionDesc[r] = d;
                return Label(c, lx, y0 + r * row + U * 2f, lw, text);
            }
            RowLabel(0, "Mode");
            _modeButton = Button(c, bx, y0, bw, "", CycleMode);
            _modeLabel = Label(c, bx, y0, 1, ""); // (kept for older refresh code; unused)
            RowLabel(1, "Start");
            _newMapButton = Button(c, bx, y0 + row, bw, "", ToggleNewMapOrSave);
            _mapRowLabels[0] = RowLabel(2, "Map");
            _themeButton = Button(c, bx, y0 + 2 * row, bw, "", () => ChangeMap(m =>
            {
                List<ZXMapThemeType> themes = NewMapGame.Themes();
                m.Theme = themes[(themes.IndexOf(m.Theme) + 1) % themes.Count];
            }));
            _mapRowLabels[1] = RowLabel(3, "Size");
            _sizeButton = Button(c, bx, y0 + 3 * row, bw, "", () => ChangeMap(m => m.Size = (Math.Max(0, m.Size) + 1) % NewMapGame.Sizes.Length));
            _mapRowLabels[2] = RowLabel(4, "Days");
            _durationButton = Button(c, bx, y0 + 4 * row, bw, "", () => ChangeMap(m => m.Duration = (m.Duration + 1) % NewMapGame.Durations.Length));
            _mapRowLabels[3] = RowLabel(5, "Infected");
            _infectedButton = Button(c, bx, y0 + 5 * row, bw, "", () => ChangeMap(m => m.Infected = (m.Infected + 1) % NewMapGame.InfectedLevels.Length));
            // A save instead of a new map: the list takes the place of the four map rows (host); clients read its name.
            _saveText = Label(c, 0, y0 + 2 * row + U * 2f, half, "");
            _mapDetails = Label(c, 0, y0 + 3 * row + U * 2f, half, "");
            _saves = List(c, 0, y0 + 2 * row, half, 4 * row - U * 3f, ("Multiplayer saves", 100f));
            _saves.SelectedItemChanged += _ =>
            {
                int i = _saves.SelectedIndex;
                if (Session.IsHost && i >= 0 && i < _saveNames.Count && _saveNames[i] != Session.SaveName) Session.SetSave(_saveNames[i]);
            };
            RowLabel(6, "Resources");
            _lobbyResourcesButton = Button(c, bx, y0 + 6 * row, bw, "", () =>
            {
                if (!Session.IsHost) return;
                _resourceChoice = (_resourceChoice + 1) % Settlements.ResourceBoost.Choices.Length;
                Session.SetGameOptions(Settlements.ResourceBoost.Choices[_resourceChoice], _debugLogs);
            });
            RowLabel(7, "Debug logs");
            _lobbyDebugButton = Button(c, bx, y0 + 7 * row, bw, "", () =>
            {
                if (!Session.IsHost) return;
                _debugLogs = !_debugLogs;
                Session.SetGameOptions(Settlements.ResourceBoost.Choices[_resourceChoice], _debugLogs);
            });
            // Right: the map preview on top, the chat below it.
            float rx = half + U * 10f, rw = w - rx, previewH = U * 96f;
            MapPreview.Create(c, new RectangleF(rx, y0, rw, previewH), new RectangleF(rx, y0, rw, previewH));
            float chatTop = y0 + previewH + U * 4f;
            for (int i = 0; i < _chatLines.Length; i++) _chatLines[i] = Label(c, rx, chatTop + i * U * 19f, rw, "");
            float chatY = Math.Min(bottom - U * 30f, chatTop + _chatLines.Length * U * 19f + U * 4f);
            _chatField = Field(c, rx, chatY, rw, "", "message, Enter sends");
            _chatField.MaxLength = 120;
            _chatField.Submitted += f => { Session.Chat(f.Value); f.SetValue(""); };
            // Bottom row as fractions of the page width: Ready/Start | Leave | Invite Steam friends | status
            _readyStartButton = Button(c, 0, bottom, w * 0.21f, "", ReadyOrStart);
            _leaveButton = Button(c, w * 0.23f, bottom, w * 0.14f, "Leave", () => Session.Leave("left the lobby"));
            _inviteButton = Button(c, w * 0.39f, bottom, w * 0.25f, "Invite Steam friends", SteamNet.Invite);
            _lobbyStatus = Label(c, w * 0.66f, bottom + U * 2f, w * 0.34f, "");
        }

        /// <summary>Host: start on a new map, or continue a multiplayer save (the newest one; the list picks another).</summary>
        private static void ToggleNewMapOrSave()
        {
            if (!Session.IsHost) return;
            if (Session.Mode != "newmap") { Session.SetNewMap(Session.MapSettings); return; }
            string save = DefaultSave();
            if (save == null) { _lobbyStatus.Text = "No multiplayer saves yet."; return; }
            Session.SetSave(save);
        }

        private static void CycleMode()
        {
            if (!Session.IsHost) return;
            Session.SetGameMode((Session.GameMode)(((int)Session.Kind + 1) % Session.GameModeNames.Length));
        }

        /// <summary>Host: change one of the new-map settings (and switch to a new map).</summary>
        private static void ChangeMap(Action<NewMapGame.Settings> change)
        {
            if (!Session.IsHost) return;
            NewMapGame.Settings m = NewMapGame.Settings.Parse(Session.MapSettings.Serialize(false));
            change(m);
            Session.SetNewMap(m);
        }

        /// <summary>The newest normal save (not the game's automatic _Crash/_Backup copies).</summary>
        private static string DefaultSave() =>
            SaveGames().FirstOrDefault(n => !n.EndsWith("_Crash") && !n.EndsWith("_Backup") && !n.EndsWith("~")) ?? SaveGames().FirstOrDefault();

        private static IEnumerable<string> SaveGames()
        {
            try
            {
                return new DirectoryInfo(ZXGame.get_SaveGameFolder()).GetFiles("*.zxsav")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Select(f => Path.GetFileNameWithoutExtension(f.Name))
                    .Where(n => !n.EndsWith("_Crash") && !n.EndsWith("_Backup") && !n.EndsWith("~")) // the game's automatic copies
                    .ToList();
            }
            catch (Exception ex)
            {
                Log.Error("UI: could not list save games", ex);
                return new List<string>();
            }
        }

        private static void FillSaves()
        {
            List<string> names = SaveGames().ToList();
            if (names.SequenceEqual(_saveNames)) return;
            _saveNames = names;
            _saves.DeleteAllRows();
            foreach (string n in names) _saves.AddRow(Cell(n));
            _saves.Update();
        }

        private static void CycleColor(int slot)
        {
            if (slot != Session.LocalPlayer) return;
            Session.Slot s = Session.Slots[slot - 1];
            for (int step = 1; step <= Session.ColorNames.Length; step++)
            {
                int color = (s.Color + step) % Session.ColorNames.Length;
                if (!Session.Slots.Any(o => o != s && o.Taken && o.Color == color)) { Session.SetColorTeam(color, s.Team); return; }
            }
        }

        private static void CycleTeam(int slot)
        {
            if (slot != Session.LocalPlayer) return;
            Session.Slot s = Session.Slots[slot - 1];
            // Settlement numbers 1..players in the lobby (at least 2), so two players don't see "No. 3".
            int n = Math.Max(Math.Max(2, Session.Slots.Count(o => o.Taken)), Session.Mode == "save" && Session.SaveInfo != null ? Session.SaveInfo.Count : 0);
            Session.SetColorTeam(s.Color, s.Team >= n ? 1 : s.Team + 1);
        }

        private static void SlotAction(int slot)
        {
            if (!Session.IsHost || slot == 1) return;
            Session.Slot s = Session.Slots[slot - 1];
            if (s.Taken) Session.Kick(slot);
            else Session.SetSlotOpen(slot, !s.Open);
        }

        private static void ReadyOrStart()
        {
            if (Session.IsHost) Session.StartWithCountdown();
            else if (Session.Current == Session.Phase.Lobby && Session.LocalPlayer >= 1) Session.SetReady(!Session.Slots[Session.LocalPlayer - 1].Ready);
        }

        // Blue, Green, Yellow, Purple (Session.ColorNames); never red, that is the zombies.
        internal static Color SlotColor(int color) => SlotColors[Math.Max(0, color) % SlotColors.Length];

        private static readonly Color[] SlotColors ={ Color.FromArgb(90, 150, 255), Color.FromArgb(110, 220, 110), Color.FromArgb(240, 220, 80), Color.FromArgb(190, 120, 255) };

        // ================= test hook =================

        private static readonly System.Diagnostics.Stopwatch TestPoll = System.Diagnostics.Stopwatch.StartNew();

        /// <summary>
        /// Test hook: uicmd[.iN].trigger in the mod folder holds one command per line, run as if the player clicked:
        /// show | close | page N | refresh | host [name] | hostlocal [name] | join address[:port] | ready | start | chat text.
        /// </summary>
        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class TestPatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                if (TestPoll.ElapsedMilliseconds < 300) return;
                TestPoll.Restart();
                try
                {
                    string path = Path.Combine(ModEntry.Mod.ModPath, "uicmd" + Instance.FileSuffix + ".trigger");
                    if (!File.Exists(path)) return;
                    string[] lines = File.ReadAllLines(path);
                    File.Delete(path);
                    foreach (string raw in lines) RunTestCommand(raw.Trim());
                }
                catch (Exception ex)
                {
                    Log.Error("UI: test command failed", ex);
                }
            }
        }

        private static void RunTestCommand(string line)
        {
            if (line.Length == 0) return;
            Log.Info("UI: test command '" + line + "'");
            string[] p = line.Split(new[] { ' ' }, 2);
            string arg = p.Length > 1 ? p[1].Trim() : "";
            switch (p[0].ToLowerInvariant())
            {
                case "show": Show(); break;
                case "close": Close(leave: true); break;
                case "page": if (_window != null) SelectPage(int.Parse(arg)); break;
                case "refresh": Search(); break;
                case "host":
                case "hostlocal":
                    if (arg.Length > 0) _nameField?.SetValue(arg);
                    if (Session.Host(PlayerName(), Session.DefaultPort, p[0] == "host", _hostPasswordField?.Value ?? ""))
                    {
                        SteamNet.HostLobby(SteamNet.Ready ? _steamKind : SteamNet.LobbyKind.Off);
                        Session.SetNewMap(Session.MapSettings); // same default as the Create lobby button
                    }
                    break;
                case "join":
                    _ipField?.SetValue(arg);
                    ConnectDirect();
                    break;
                case "ready": ReadyOrStart(); break;
                case "start": Session.StartWithCountdown(); break;
                case "chat": Session.Chat(arg); break;
                case "slot": SlotAction(int.Parse(arg)); break;
                case "color": CycleColor(Session.LocalPlayer); break;
                case "team": CycleTeam(Session.LocalPlayer); break;
                case "mode": CycleMode(); break;
                case "leave": Session.Leave("left the lobby"); break;
                case "save": Session.SetSave(arg); break;
                case "newmap": Session.SetNewMap(NewMapGame.Settings.Parse(arg)); break; // newmap theme,duration,infected
                case "maptheme": ChangeMap(m => { List<ZXMapThemeType> t = NewMapGame.Themes(); m.Theme = t[(t.IndexOf(m.Theme) + 1) % t.Count]; }); break;
                case "hostpw": _hostPasswordField?.SetValue(arg); break;
                case "steam": _steamKind = arg == "off" ? SteamNet.LobbyKind.Off : arg == "public" ? SteamNet.LobbyKind.Public : SteamNet.LobbyKind.FriendsOnly; Refresh(); break;
                case "invite": SteamNet.Invite(); break;
                case "pw": _joinPasswordField?.SetValue(arg); break;
            }
        }

        // ================= refresh =================

        private static readonly string[] ModeDescriptions =
        {
            "Everyone plays one shared colony: one economy, army and research.",
            "Each settlement is its own colony (own economy, army, research); all against the zombies.",
            "Each settlement is its own colony, and the settlements fight each other as well.",
        };

        private static void SetOptionDescriptions(bool inLobby, bool newMap)
        {
            NewMapGame.Settings m = Session.MapSettings;
            int size = m.Size < 0 ? 1 : m.Size;
            int cells = NewMapGame.Sizes[size].Cells;
            string[] text =
            {
                ModeDescriptions[Math.Max(0, Math.Min(ModeDescriptions.Length - 1, (int)Session.Kind))],
                newMap ? "A new random map, made from the rows below." : "Continue a game from the multiplayer save folder.",
                NewMapGame.ThemeDescription(m.Theme),
                cells + " x " + cells + " cells" + (size == 0 ? ", the game's own size." : size == 1 ? ": room for every settlement." : ": the largest map, the heaviest for the PC."),
                "The final swarm comes at the end of day " + NewMapGame.Durations[m.Duration].Label.Split(' ')[0] + ".",
                "Zombies on the map: " + (NewMapGame.InfectedLevels[m.Infected].Factor * 100f).ToString("0") + "% of the game's base number (\"high\" = 100%).",
                Session.ResourceFactor == 1f ? "Income, storage and start stock as in the game."
                    : "Income, storage, food, energy, workers and start stock x" + Session.ResourceFactor.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + ".",
                Session.DebugLogs ? "Records every tick, to find bugs afterwards. Costs speed." : "No recording per tick: the lightest load.",
            };
            for (int r = 0; r < _optionDesc.Length; r++)
            {
                if (_optionDesc[r] == null) continue;
                bool mapRow = r >= 2 && r <= 5;
                _optionDesc[r].Visible = inLobby && (!mapRow || newMap);
                string t = text[r] ?? "";
                if (_optionDesc[r].Text != t) _optionDesc[r].Text = t.Length == 0 ? " " : t;
            }
        }

        private static void Refresh()
        {
            if (_window == null) return;
            try
            {
                Session.Phase previous = _lastPhase;
                _lastPhase = Session.Current;
                if (Session.Current >= Session.Phase.Starting && previous < Session.Phase.Starting)
                {
                    Close(leave: false); // the game is loading
                    return;
                }
                // Back from a lobby (kicked, left, or the host closed it): the Find list still showed the old lobbies.
                if (Session.Current == Session.Phase.Idle && previous == Session.Phase.Lobby)
                {
                    _statusBeforeSearch = string.IsNullOrEmpty(Session.Status) ? "" : Session.Status.TrimEnd('.') + ". ";
                    Search();
                }
                SetText(_scopeButton, _hostOnNetwork ? "LAN / internet" : "This PC only");
                SetText(_steamButton, !SteamNet.Ready ? "Steam not available" : _steamKind == SteamNet.LobbyKind.Off ? "Off" : _steamKind == SteamNet.LobbyKind.Public ? "Public (anyone can find it)" : "Friends only");
                _inviteButton.Visible = Session.Current == Session.Phase.Lobby && SteamNet.InLobby;
                if (Session.IsHost) // a chosen save sets its own multiplier
                {
                    int i = Array.IndexOf(Settlements.ResourceBoost.Choices, Session.ResourceFactor);
                    if (i >= 0) _resourceChoice = i;
                }
                SetText(_resourcesButton,Settlements.ResourceBoost.Label(Settlements.ResourceBoost.Choices[_resourceChoice])
                                          + (_resourceChoice == 0 ? " (the game's own)" : " (income, capacity, start)") + " >");
                SetText(_debugButton, _debugLogs ? "On (records every tick) >" : "Off (least load) >");
                bool inLobby = Session.Current == Session.Phase.Lobby;
                if (Session.Current == Session.Phase.Connecting) _findStatus.Text = Session.Status;
                else if (Session.Current == Session.Phase.Idle && !string.IsNullOrEmpty(Session.Status)) _findStatus.Text = Session.Status;

                _lobbyTitle.Text = !inLobby ? "Not in a lobby: find or host a game first."
                    : Session.IsHost ? "Your lobby (port " + Session.TcpPort + (Session.HasPassword ? ", password" : "") + ", " + (BuildInfo.Release ?? "build " + BuildInfo.Id) + ")"
                    : "Lobby of " + Session.Slots[0].Name + " (you are player " + Session.LocalPlayer + ")";
                _teamHeader.Visible = Session.SettlementsOn;
                string more = Session.IsHost ? " >" : ""; // clients see the host's choices, without the "click to change" mark
                _modeButton.Visible = inLobby;
                SetText(_modeButton, Session.GameModeNames[(int)Session.Kind] + more);
                _modeLabel.Text = "";
                _lobbyResourcesButton.Visible = inLobby;
                SetText(_lobbyResourcesButton, Settlements.ResourceBoost.Label(Session.ResourceFactor)
                                               + (Session.ResourceFactor == 1f ? " (the game's own)" : " (income, capacity, start)") + more);
                _lobbyDebugButton.Visible = inLobby;
                SetText(_lobbyDebugButton, (Session.DebugLogs ? "On (records every tick)" : "Off (least load)") + more);
                for (int i = 0; i < 4; i++)
                {
                    Session.Slot s = Session.Slots[i];
                    bool me = inLobby && s.Player == Session.LocalPlayer;
                    _slotName[i].Text = !inLobby ? "" : s.Taken ? s.Name + (me ? " (you)" : "") + (s.Player == 1 ? " [host]" : "") : s.Open ? "(open)" : "(closed)";
                    _slotName[i].ColorHue = s.Taken ? SlotColors[s.Color % SlotColors.Length] : Color.Gray;
                    _slotColor[i].Visible = inLobby && s.Taken;
                    _slotTeam[i].Visible = inLobby && s.Taken && Session.SettlementsOn; // phase C: same number = shared settlement
                    SetText(_slotColor[i], Session.ColorNames[s.Color % Session.ColorNames.Length] + (me ? " >" : ""));
                    SetText(_slotTeam[i], "No. " + s.Team + (me ? " >" : ""));
                    _slotReady[i].Text = inLobby && s.Taken ? (s.Player == 1 ? "host" : s.Ready ? "ready" : "not ready") : "";
                    _slotReady[i].ColorHue = s.Ready ? Color.LightGreen : Color.Salmon;
                    bool hostAction = inLobby && Session.IsHost && s.Player != 1;
                    _slotAction[i].Visible = hostAction;
                    if (hostAction) SetText(_slotAction[i], s.Taken ? "Kick" : s.Open ? "Close slot" : "Open slot");
                }
                bool newMap = Session.Mode == "newmap";
                bool hostControls = inLobby && Session.IsHost;
                // New map: four rows (map, size, days, infected). A save: the host's list in their place, or its name for clients.
                _newMapButton.Visible = inLobby;
                SetText(_newMapButton, (newMap ? "New map" : "Continue a save") + more);
                foreach (ZXButtonScreen b in new[] { _themeButton, _sizeButton, _durationButton, _infectedButton }) b.Visible = inLobby && newMap;
                foreach (DXTextObject l in _mapRowLabels) l.Visible = inLobby && newMap;
                SetText(_themeButton, NewMapGame.ThemeName(Session.MapSettings.Theme) + more);
                SetText(_sizeButton, NewMapGame.SizeLabel(Session.MapSettings.Size < 0 ? 1 : Session.MapSettings.Size) + more);
                SetText(_durationButton, NewMapGame.Durations[Session.MapSettings.Duration].Label + more);
                SetText(_infectedButton, NewMapGame.InfectedLevels[Session.MapSettings.Infected].Label + more);
                SetOptionDescriptions(inLobby, newMap);
                _saveText.Text = inLobby && !newMap && !hostControls ? "Save: " + (string.IsNullOrEmpty(Session.SaveName) ? "(none chosen)" : Session.SaveName) : "";
                _mapDetails.Text = "";
                _saves.Visible = hostControls && !newMap;
                if (hostControls)
                {
                    FillSaves();
                    int sel = newMap ? -1 : _saveNames.IndexOf(Session.SaveName);
                    if (sel >= 0 && _saves.SelectedIndex != sel) _saves.SelectedIndex = sel;
                }
                List<string> chat = Session.ChatLines;
                for (int i = 0; i < _chatLines.Length; i++)
                {
                    int index = chat.Count - _chatLines.Length + i;
                    _chatLines[i].Text = inLobby && index >= 0 ? chat[index] : "";
                }
                _chatField.Object.Visible = inLobby;
                MapPreview.Update(inLobby, Session.IsHost);
                _readyStartButton.Visible = inLobby;
                _leaveButton.Visible = inLobby;
                if (inLobby)
                {
                    if (Session.IsHost)
                    {
                        string why = Session.CannotStartReason();
                        SetText(_readyStartButton, "Start game");
                        _lobbyStatus.Text = why ?? "Everyone is ready.";
                    }
                    else
                    {
                        bool ready = Session.Slots[Session.LocalPlayer - 1].Ready;
                        SetText(_readyStartButton, ready ? "Not ready" : "Ready");
                        _lobbyStatus.Text = ready ? "Waiting for the host to start." : "Press Ready when you are.";
                    }
                }
                else _lobbyStatus.Text = "";
                SelectPage(inLobby ? PageLobby : _window.TabControl.SelectedIndex == PageLobby ? PageFind : _window.TabControl.SelectedIndex);
            }
            catch (Exception ex)
            {
                Log.Error("UI: refresh failed", ex);
            }
        }
    }
}
