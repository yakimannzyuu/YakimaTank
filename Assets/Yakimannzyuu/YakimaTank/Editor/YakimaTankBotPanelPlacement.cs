using System;
using System.Collections.Generic;
using System.Linq;
using UdonSharp;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using VRC.SDKBase;
using VRC.Udon;
using BotSettings = Yakimannzyuu.YakimaTank.YakimaTankBotModeSettings;

namespace Yakimannzyuu.YakimaTank.Editor
{
    public sealed class BotPanelResult
    {
        public bool Succeeded;
        public string Error;

        /// <summary>この呼び出しで行を作った（false なら前からあった行をそのまま使った）。</summary>
        public bool Created;

        public BotSettings Settings;
        public readonly List<string> Changes = new List<string>();

        /// <summary>置く前か置いた後の確かめで見つけた所。1 つでもあれば失敗。</summary>
        public readonly List<string> Problems = new List<string>();
    }

    /// <summary>
    /// 管理パネルの下段（<see cref="YakimaTankResetPanelPlacement.VehicleRowsName"/>）に、Bot の設定の受付 1 個と、車両ごとの行・モードのボタン・Bot の部品を置く（#6 SPEC §4）。
    /// Bot の部品（<see cref="YakimaTankBotDriver"/>）を車両の Prefab に入れないのは、設定の受付と一覧がシーンの物で、Prefab からは指せないため。
    /// 上段の共通操作欄には触れない（<see cref="YakimaTankResetPanelPlacement"/> の担当）。
    /// 行と車両の対応は、配置が渡す対応情報（<see cref="PlacementResult.FieldVehicles"/>）を、車両の参照で一覧の番号に合わせて決める。名前や順番からは推測しない。
    /// 2 回目以降は置き直さず、車両の一覧・受付・配置枠の情報・Bot の巡回の経路だけを入れ直す。手で変えた部品は、直さずに理由を出して止める。
    /// </summary>
    public static class YakimaTankBotPanelPlacement
    {
        public const string SettingsName = "BotModeSettings";
        public const string BoardName = "Board";
        public const string RowPrefix = "BotRow_";
        public const string ButtonPrefix = "Mode_";

        /// <summary>1 行のボタンの数（なし・移動だけ・攻撃もする）。</summary>
        public const int ButtonsPerRow = 3;

        /// <summary>下段の板の幅（m）。上段の板より広い。</summary>
        public const float BoardWidth = 2.6f;

        /// <summary>行の間隔の上限（m）と、全部の行に使える高さ（m）。台数が多ければ間隔を詰める。</summary>
        private const float MaxRowPitch = 0.14f;

        private const float RowsHeight = 0.98f;
        private const float FirstRowY = 0.14f;
        private const float BoardMargin = 0.02f;
        private const float ButtonWidth = 0.22f;
        private const float ButtonDepth = 0.04f;
        private const float PositionTolerance = 0.0005f;
        private const float AngleTolerance = 0.05f;

        private const string IdentityName = "Identity";
        private const string HealthName = "Health";
        private const string ControlName = "Control";
        private const string RequestName = "Request";
        internal const string DriverName = "Driver";
        private const string NormalFaceName = "NormalFace";
        private const string SelectedFaceName = "SelectedFace";
        private const string PendingFaceName = "PendingFace";
        private const string LabelName = "Label";
        private const string UndoName = "YakimaTank の Bot の設定の行";

        private static readonly string[] MaterialNames = { "Board", "Frame", "Bar", "Fire" };

        private enum PartKind
        {
            Empty,
            Box,
            Label
        }

        /// <summary>行の部品 1 つの、あるべき形。作るときも確かめるときもこれを使う（作り方と確かめ方が食い違わないように）。</summary>
        private sealed class Part
        {
            public string Name;
            public PartKind Kind;
            public Vector3 Position;

            /// <summary>箱の大きさ。文字は幅と高さ。</summary>
            public Vector3 Size;

            /// <summary><see cref="MaterialNames"/> の番号。</summary>
            public int Material;

            public int FontSize;
            public TextAnchor Anchor;
            public string Text;
            public Type Behaviour;
            public Vector3? Collider;

            /// <summary>実行中に出し入れする面。表示の有無は確かめない。</summary>
            public bool IsFace;

            public readonly List<Part> Children = new List<Part>();
        }

        /// <summary>
        /// 行を置くか、今ある行の参照を入れ直す。全車両リセットのパネルの後、シーンの保存の前に呼ぶ。
        /// font を省いた場合は、新しい文字と Unity 標準フォントの文字に馬酔木明朝を使う。
        /// </summary>
        public static BotPanelResult Ensure(Scene scene, PlacementResult placement, Font font = null)
        {
            var result = new BotPanelResult();
            if (!scene.IsValid() || !scene.isLoaded)
            {
                result.Error = "シーンが読み込まれていません。";
                return result;
            }

            if (placement == null || !placement.Succeeded)
            {
                result.Error = "フィールドの車両の配置が済んでいないので、Bot の行を置けません。";
                return result;
            }

            List<YakimaTankVehicleRegistry> registries = YakimaTankSceneRegistry.FindRegistries(scene);
            List<YakimaTankResetController> controllers = YakimaTankSceneRegistry.FindResetControllers(scene);
            if (registries.Count != 1 || controllers.Count != 1)
            {
                result.Error = $"車両の一覧が {registries.Count} 個、全車両リセットの受付が {controllers.Count} 個あります（各 1 個のはずです）。Bot の行は変えずに止めました。";
                return result;
            }

            IReadOnlyList<YakimaTankFieldVehicleInfo> vehicles = placement.FieldVehicles;
            result.Problems.AddRange(MappingProblems(registries[0], vehicles));
            result.Problems.AddRange(StructureProblems(scene, vehicles.Count));
            Transform rowsRoot = FindRowsRoot(scene, out string rootProblem);
            if (rowsRoot == null)
            {
                result.Problems.Add(rootProblem);
            }

            if (result.Problems.Count > 0)
            {
                result.Error = "Bot の行を、変えずに止めました: " + string.Join(" / ", result.Problems.Distinct());
                return result;
            }

            Font panelFont = font != null ? font : YakimaTankResetPanelPlacement.LoadPanelFont();
            if (panelFont == null)
            {
                result.Error = YakimaTankResetPanelPlacement.MissingPanelFont;
                return result;
            }

            BotSettings settings = YakimaTankSceneRegistry.FindBotModeSettings(scene).FirstOrDefault();
            if (settings == null)
            {
                if (!YakimaTankResetPanelPlacement.TryLoadMaterials(MaterialNames, out Material[] materials, out string error))
                {
                    result.Error = error;
                    return result;
                }

                settings = Build(rowsRoot, vehicles.Count, materials, panelFont);
                foreach (Transform child in rowsRoot)
                {
                    Undo.RegisterCreatedObjectUndo(child.gameObject, UndoName);
                }

                EditorSceneManager.MarkSceneDirty(scene);
                result.Created = true;
                result.Changes.Add($"Bot の設定の受付と {vehicles.Count} 行を置いた: {PathOf(rowsRoot)}");
            }
            else if (!HasDrivers(rowsRoot))
            {
                foreach (YakimaTankBotPanelRow row in settings.rows)
                {
                    Create(DriverPart(), row.transform, null, null);
                    Undo.RegisterCreatedObjectUndo(row.transform.Find(DriverName).gameObject, UndoName);
                    WireDriver(row);
                }

                EditorSceneManager.MarkSceneDirty(scene);
                result.Changes.Add($"今ある {settings.rows.Length} 行に、Bot の部品を足した: {PathOf(rowsRoot)}");
            }

            result.Settings = settings;
            Rewire(scene, vehicles, result.Changes);
            if (YakimaTankResetPanelPlacement.ApplyFont(FindPanel(scene, out _), panelFont, onlyDefault: font == null))
            {
                result.Changes.Add("パネルの文字のフォントを変えた: " + panelFont.name);
            }

            result.Problems.AddRange(YakimaTankSceneRegistry.Check(scene));
            result.Problems.AddRange(YakimaTankSceneRegistry.CheckBotField(scene, vehicles));
            if (result.Problems.Count > 0)
            {
                result.Error = "Bot の行を置いた後の確かめで問題が出ました。" + YakimaTankScenePlacement.LeftoverNote + ": " + string.Join(" / ", result.Problems.Distinct());
                return result;
            }

            result.Succeeded = true;
            return result;
        }

        // ---- 部品の計画 ----

        private static float RowPitch(int count)
        {
            return Mathf.Min(MaxRowPitch, RowsHeight / Mathf.Max(count, 1));
        }

        internal static string RowName(int index)
        {
            return RowPrefix + (index + 1).ToString("00");
        }

        /// <summary><see cref="YakimaTankResetPanelPlacement.VehicleRowsName"/> の下に置く部品。前は -Z。drivers が false なら、Bot の部品ができる前の版の形。</summary>
        private static List<Part> Plan(int count, bool drivers = true)
        {
            float pitch = RowPitch(count);
            float height = pitch * count + BoardMargin * 2f;
            var parts = new List<Part>
            {
                new Part { Name = SettingsName, Behaviour = typeof(BotSettings) },
                new Part
                {
                    // 上段の板より前に出す。後ろに置くと、下段の真ん中が上段の板の端で段になる。
                    Name = BoardName, Kind = PartKind.Box, Material = 0,
                    Position = new Vector3(0f, FirstRowY + pitch * 0.5f + BoardMargin - height * 0.5f, 0.01f),
                    Size = new Vector3(BoardWidth, height, 0.02f)
                }
            };

            for (int index = 0; index < count; index++)
            {
                var row = new Part { Name = RowName(index), Position = new Vector3(0f, FirstRowY - pitch * index, 0f), Behaviour = typeof(YakimaTankBotPanelRow) };
                row.Children.Add(RowLabel(IdentityName, -0.94f, 0.56f, pitch));
                row.Children.Add(RowLabel(HealthName, -0.42f, 0.44f, pitch));
                row.Children.Add(RowLabel(ControlName, -0.045f, 0.25f, pitch));
                row.Children.Add(RowLabel(RequestName, 0.32f, 0.44f, pitch));
                for (int mode = 0; mode < ButtonsPerRow; mode++)
                {
                    row.Children.Add(ModeButton(mode, pitch));
                }

                if (drivers)
                {
                    row.Children.Add(DriverPart());
                }

                parts.Add(row);
            }

            return parts;
        }

        private static Part DriverPart()
        {
            return new Part { Name = DriverName, Behaviour = typeof(YakimaTankBotDriver) };
        }

        private static bool HasDrivers(Transform rowsRoot)
        {
            return rowsRoot.GetComponentsInChildren<YakimaTankBotDriver>(true).Length > 0;
        }

        private static Part RowLabel(string name, float x, float width, float pitch)
        {
            return new Part
            {
                Name = name, Kind = PartKind.Label, Position = new Vector3(x, 0f, -0.01f), Size = new Vector3(width, pitch, 0f),
                FontSize = FontSize(30, pitch), Anchor = TextAnchor.MiddleLeft, Text = "—"
            };
        }

        private static int FontSize(int size, float pitch)
        {
            return Mathf.RoundToInt(size * pitch / MaxRowPitch);
        }

        private static Part ModeButton(int mode, float pitch)
        {
            float height = pitch * 0.8f;
            var size = new Vector3(ButtonWidth, height, ButtonDepth);
            var button = new Part
            {
                Name = ButtonPrefix + mode, Position = new Vector3(0.67f + 0.24f * mode, 0f, -0.02f), Behaviour = typeof(YakimaTankBotModeButton), Collider = size
            };
            button.Children.Add(new Part { Name = NormalFaceName, Kind = PartKind.Box, Size = size, Material = 1, IsFace = true });
            button.Children.Add(FramedFace(SelectedFaceName, size, 2));
            button.Children.Add(FramedFace(PendingFaceName, size, 3));
            button.Children.Add(new Part
            {
                Name = LabelName, Kind = PartKind.Label, Position = new Vector3(0f, 0f, -ButtonDepth * 0.5f - 0.005f), Size = new Vector3(ButtonWidth, height, 0f),
                FontSize = FontSize(32, pitch), Anchor = TextAnchor.MiddleCenter, Text = YakimaTankBotModeButton.LabelText(mode, YakimaTankBotModeButton.FaceNormal)
            });
            return button;
        }

        /// <summary>暗い面を色の枠で囲む。面を色で塗ると、白い文字が読みにくくなるため。</summary>
        private static Part FramedFace(string name, Vector3 size, int material)
        {
            var face = new Part { Name = name, IsFace = true };
            face.Children.Add(new Part { Name = "Outline", Kind = PartKind.Box, Size = new Vector3(size.x, size.y, size.z * 0.75f), Material = material });
            face.Children.Add(new Part { Name = "Fill", Kind = PartKind.Box, Size = new Vector3(size.x - 0.024f, size.y - 0.024f, size.z) });
            return face;
        }

        // ---- 作る ----

        /// <summary>
        /// 行と設定の受付を rowsRoot の下に作り、部品どうしの参照をつなぐ。車両の一覧・受付・配置枠の情報は入れない（<see cref="Rewire"/>）。
        /// PlayMode のテストは、これをプレビューのシーンで呼んで Prefab にする。
        /// </summary>
        internal static BotSettings Build(Transform rowsRoot, int count, Material[] materials, Font font)
        {
            foreach (Part part in Plan(count))
            {
                Create(part, rowsRoot, materials, font);
            }

            BotSettings settings = rowsRoot.Find(SettingsName).GetComponent<BotSettings>();
            settings.rows = Enumerable.Range(0, count).Select(index => rowsRoot.Find(RowName(index)).GetComponent<YakimaTankBotPanelRow>()).ToArray();
            for (int index = 0; index < count; index++)
            {
                YakimaTankBotPanelRow row = settings.rows[index];
                row.settings = settings;
                row.vehicleIndex = index;
                row.identityText = TextOf(row, IdentityName);
                row.healthText = TextOf(row, HealthName);
                row.controlText = TextOf(row, ControlName);
                row.requestText = TextOf(row, RequestName);
                row.buttons = Enumerable.Range(0, ButtonsPerRow).Select(mode => row.transform.Find(ButtonPrefix + mode).GetComponent<YakimaTankBotModeButton>()).ToArray();
                for (int mode = 0; mode < ButtonsPerRow; mode++)
                {
                    YakimaTankBotModeButton button = row.buttons[mode];
                    button.row = row;
                    button.mode = mode;
                    button.normalFace = button.transform.Find(NormalFaceName).gameObject;
                    button.selectedFace = button.transform.Find(SelectedFaceName).gameObject;
                    button.pendingFace = button.transform.Find(PendingFaceName).gameObject;
                    button.labelText = TextOf(button, LabelName);
                    button.selectedFace.SetActive(false);
                    button.pendingFace.SetActive(false);
                    Finish(button);
                }

                Finish(row);
                WireDriver(row);
            }

            Finish(settings);
            return settings;
        }

        private static void WireDriver(YakimaTankBotPanelRow row)
        {
            YakimaTankBotDriver driver = row.transform.Find(DriverName).GetComponent<YakimaTankBotDriver>();
            driver.settings = row.settings;
            driver.vehicleIndex = row.vehicleIndex;
            Finish(driver);
        }

        private static void Create(Part part, Transform parent, Material[] materials, Font font)
        {
            Transform created;
            switch (part.Kind)
            {
                case PartKind.Box:
                    created = YakimaTankResetPanelPlacement.Box(parent, part.Name, part.Position, part.Size, materials[part.Material]);
                    break;
                case PartKind.Label:
                    created = YakimaTankResetPanelPlacement.Label(parent, part.Name, part.Position, part.Size, part.FontSize, part.Anchor, part.Text, font).transform.parent;
                    break;
                default:
                    created = YakimaTankSetupService.CreateInScene(parent.gameObject.scene, part.Name).transform;
                    created.SetParent(parent, false);
                    created.localPosition = part.Position;
                    break;
            }

            if (part.Collider.HasValue)
            {
                created.gameObject.AddComponent<BoxCollider>().size = part.Collider.Value;
            }

            if (part.Behaviour != null)
            {
                UdonSharpUndo.AddComponent(created.gameObject, part.Behaviour);
            }

            foreach (Part child in part.Children)
            {
                Create(child, created, materials, font);
            }
        }

        private static Text TextOf(Component owner, string name)
        {
            return owner.transform.Find(name + "/Text")?.GetComponent<Text>();
        }

        private static void Finish(UdonSharpBehaviour behaviour)
        {
            UdonSharpEditorUtility.CopyProxyToUdon(behaviour);
            if (YakimaTankSetupService.TryGetSyncType(behaviour.GetType(), out Networking.SyncType sync))
            {
                UdonSharpEditorUtility.GetBackingUdonBehaviour(behaviour).SyncMethod = sync;
            }
        }

        // ---- 参照の入れ直し ----

        /// <summary>
        /// 一覧・受付・配置枠の情報を、今の一覧の順で入れ直す。同じなら書かない。設定の受付がなければ何もしない。
        /// 対応情報にない車両の行は、空の名前と未知のチームにする（確かめで止まる）。
        /// </summary>
        internal static void Rewire(Scene scene, IReadOnlyList<YakimaTankFieldVehicleInfo> vehicles, List<string> changes)
        {
            YakimaTankVehicleRegistry registry = YakimaTankSceneRegistry.FindRegistries(scene).FirstOrDefault();
            if (registry == null)
            {
                return;
            }

            YakimaTankFieldVehicleInfo[] ordered = registry.vehicles.Select(v => vehicles.FirstOrDefault(info => info.VehicleSync == v)).ToArray();
            if (Apply(scene, registry, ordered.Select(v => v?.SlotName ?? "").ToArray(), ordered.Select(v => v?.TeamId ?? BotSettings.TeamUnknown).ToArray(),
                    ordered.Select(v => v?.DisplayName ?? "").ToArray(), ordered.Select(v => v == null ? NoRoute : (v.PatrolRoute, v.PatrolLoopStart)).ToArray()))
            {
                changes.Add("Bot の行に、車両の一覧・リセットの受付・配置枠の情報・巡回の経路を入れた");
            }
        }

        /// <summary>
        /// 車両の一覧を書き換えた直後に、配置枠の情報を同じ車両の新しい番号へ移す。前の一覧にない車両は枠が分からないので未知にし、
        /// フィールドの更新が対応を入れ直すまで確かめで止める。そのままにすると、別の車両を前の枠の名前とチームで出す。
        /// </summary>
        internal static void FollowRegistry(Scene scene, YakimaTankVehicleRegistry registry, YakimaTankVehicleSync[] before)
        {
            BotSettings settings = YakimaTankSceneRegistry.FindBotModeSettings(scene).FirstOrDefault();
            if (settings == null)
            {
                return;
            }

            int[] from = registry.vehicles.Select(v => Array.IndexOf(before, v)).ToArray();
            (Vector3[] Points, int LoopStart)[] routes = Rows(settings).Select(DriverOf).Select(d => d == null ? NoRoute : (d.route, d.routeLoopStart)).ToArray();
            Apply(scene, registry, from.Select(i => At(settings.slotNames, i, "")).ToArray(), from.Select(i => At(settings.teamIds, i, BotSettings.TeamUnknown)).ToArray(),
                from.Select(i => At(settings.displayNames, i, "")).ToArray(), from.Select(i => At(routes, i, NoRoute)).ToArray());
        }

        private static (Vector3[] Points, int LoopStart) NoRoute => (new Vector3[0], 0);

        private static YakimaTankBotPanelRow[] Rows(BotSettings settings)
        {
            return settings.rows ?? new YakimaTankBotPanelRow[0];
        }

        internal static YakimaTankBotDriver DriverOf(YakimaTankBotPanelRow row)
        {
            return row == null ? null : row.GetComponentInChildren<YakimaTankBotDriver>(true);
        }

        /// <summary>経路が同じか。計算し直した位置の丸めの違いで、更新のたびに書き換えないように許容差を付ける。</summary>
        internal static bool SameRoute(YakimaTankBotDriver driver, Vector3[] route, int loopStart)
        {
            return driver.route != null && driver.route.Length == route.Length && driver.routeLoopStart == loopStart &&
                   driver.route.Zip(route, Vector3.Distance).All(d => d <= YakimaTankScenePlacement.PositionTolerance);
        }

        private static T At<T>(T[] values, int index, T missing)
        {
            return values != null && index >= 0 && index < values.Length ? values[index] : missing;
        }

        private static bool Apply(Scene scene, YakimaTankVehicleRegistry registry, string[] slotNames, int[] teamIds, string[] displayNames,
            (Vector3[] Points, int LoopStart)[] routes)
        {
            BotSettings settings = YakimaTankSceneRegistry.FindBotModeSettings(scene).FirstOrDefault();
            if (settings == null)
            {
                return false;
            }

            bool changed = false;
            YakimaTankResetController controller = YakimaTankSceneRegistry.FindResetControllers(scene).FirstOrDefault();
            if (settings.registry != registry || settings.resetController != controller || !Same(settings.slotNames, slotNames) || !Same(settings.teamIds, teamIds) ||
                !Same(settings.displayNames, displayNames))
            {
                Undo.RecordObject(settings, UndoName);
                settings.registry = registry;
                settings.resetController = controller;
                settings.slotNames = slotNames;
                settings.teamIds = teamIds;
                settings.displayNames = displayNames;
                UdonSharpEditorUtility.CopyProxyToUdon(settings);
                EditorUtility.SetDirty(settings);
                EditorUtility.SetDirty(UdonSharpEditorUtility.GetBackingUdonBehaviour(settings));
                changed = true;
            }

            foreach (YakimaTankBotDriver driver in Rows(settings).Select(DriverOf).Where(d => d != null))
            {
                (Vector3[] points, int loopStart) = At(routes, driver.vehicleIndex, NoRoute);
                if (!SameRoute(driver, points, loopStart))
                {
                    // CopyProxyToUdon は Undo を記録しない。片方だけ戻ると、確かめ（U# の側を見る）が違う経路に気づけない。
                    Component udon = UdonSharpEditorUtility.GetBackingUdonBehaviour(driver);
                    Undo.RecordObjects(new[] { driver, udon }, UndoName);
                    driver.route = points;
                    driver.routeLoopStart = loopStart;
                    UdonSharpEditorUtility.CopyProxyToUdon(driver);
                    EditorUtility.SetDirty(driver);
                    EditorUtility.SetDirty(udon);
                    changed = true;
                }
            }

            foreach (YakimaTankBotModeButton button in Rows(settings).Where(r => r != null && r.buttons != null)
                     .SelectMany(r => r.buttons).Where(b => b != null && b.row != null))
            {
                UdonBehaviour udon = UdonSharpEditorUtility.GetBackingUdonBehaviour(button);
                string text = InteractText(At(slotNames, button.row.vehicleIndex, ""), button.mode);
                if (udon.InteractionText != text)
                {
                    Undo.RecordObject(udon, UndoName);
                    udon.InteractionText = text;
                    EditorUtility.SetDirty(udon);
                    changed = true;
                }
            }

            if (changed)
            {
                EditorSceneManager.MarkSceneDirty(scene);
            }

            return changed;
        }

        private static bool Same<T>(T[] left, T[] right)
        {
            return left != null && left.SequenceEqual(right);
        }

        /// <summary>Interact の案内の文字（VRChat の UI が出す）。</summary>
        internal static string InteractText(string slotName, int mode)
        {
            return $"{slotName} の Bot：{YakimaTankBotModeButton.ModeText(mode)}";
        }

        // ---- 確かめ ----

        /// <summary>配置の対応情報と一覧が 1 対 1 に合わない所。</summary>
        private static List<string> MappingProblems(YakimaTankVehicleRegistry registry, IReadOnlyList<YakimaTankFieldVehicleInfo> vehicles)
        {
            var problems = new List<string>();
            if (vehicles.Count == 0)
            {
                problems.Add("配置枠と車両の対応情報がありません（フィールドの配置の結果を渡してください）。");
                return problems;
            }

            foreach (string id in Repeated(vehicles.Select(v => v.PlacementId)))
            {
                problems.Add("対応情報の配置 ID が重複しています: " + id);
            }

            foreach (string slot in Repeated(vehicles.Select(v => v.SlotName)))
            {
                problems.Add("対応情報の配置枠が重複しています: " + slot);
            }

            foreach (YakimaTankVehicleSync sync in Repeated(vehicles.Select(v => v.VehicleSync)))
            {
                problems.Add("対応情報の車両が重複しています: " + PathOf(sync.transform));
            }

            foreach (YakimaTankFieldVehicleInfo info in vehicles)
            {
                if (string.IsNullOrEmpty(info.PlacementId) || string.IsNullOrEmpty(info.SlotName) || !IsTeam(info.TeamId))
                {
                    problems.Add($"配置枠「{info.SlotName}」の配置 ID かチームが分かりません。");
                }

                if (info.VehicleSync == null || !registry.vehicles.Contains(info.VehicleSync))
                {
                    problems.Add($"配置枠「{info.SlotName}」の車両が、シーンの車両の一覧にありません。");
                }
            }

            foreach (YakimaTankVehicleSync sync in registry.vehicles.Where(v => v != null && vehicles.All(info => info.VehicleSync != v)))
            {
                problems.Add("車両に対応する配置枠が分かりません: " + PathOf(sync.transform));
            }

            return problems;
        }

        private static bool IsTeam(int teamId)
        {
            return teamId == BotSettings.TeamA || teamId == BotSettings.TeamB;
        }

        private static IEnumerable<T> Repeated<T>(IEnumerable<T> values) where T : class
        {
            return values.Where(v => v != null).GroupBy(v => v).Where(g => g.Count() > 1).Select(g => g.Key);
        }

        /// <summary>
        /// 行の部品の、欠け・重複・管理外の追加・手の変更・部品どうしの参照の食い違い。Bot の構成がなければ空。
        /// 車両の一覧との対応は見ないので、配置が一覧を作り直す前にも呼べる。
        /// expectedRows を渡すと、これから行を置く（か更新する）ものとして、行の数と、まだ空の行の場所も確かめる。
        /// 渡さなければ空の場所は見ない。Bot を入れていないシーンのビルドを、使わない場所のずれで止めないため。
        /// Bot の部品が 1 つもないのは前の版の行なので、問題にしない（<see cref="Ensure"/> が足し、<see cref="YakimaTankSceneRegistry.CheckBotField"/> が求める）。一部だけの欠けは問題にする。
        /// </summary>
        internal static List<string> StructureProblems(Scene scene, int? expectedRows = null)
        {
            var problems = new List<string>();
            List<BotSettings> settings = YakimaTankSceneRegistry.FindBotModeSettings(scene);
            List<YakimaTankBotPanelRow> rows = YakimaTankSceneRegistry.FindBotRows(scene);
            List<YakimaTankBotModeButton> buttons = YakimaTankSceneRegistry.FindBotButtons(scene);
            List<YakimaTankBotDriver> drivers = YakimaTankSceneRegistry.FindBotDrivers(scene);
            Transform rowsRoot = FindRowsRoot(scene, out string rootProblem);
            bool empty = settings.Count + rows.Count + buttons.Count + drivers.Count == 0 && (rowsRoot == null || rowsRoot.childCount == 0);
            if (empty && (!expectedRows.HasValue || FindPanels(scene).Count == 0))
            {
                return problems;
            }

            if (rowsRoot == null)
            {
                problems.Add(rootProblem);
                return problems;
            }

            if (!empty && settings.Count != 1)
            {
                problems.Add($"Bot の設定の受付が {settings.Count} 個あります（1 つのはずです）。");
            }

            foreach (UdonSharpBehaviour stray in settings.Cast<UdonSharpBehaviour>().Concat(rows).Concat(buttons).Concat(drivers).Where(b => !b.transform.IsChildOf(rowsRoot)))
            {
                problems.Add("管理のパネルの外に、Bot の設定の部品があります: " + PathOf(stray.transform));
            }

            if (!rowsRoot.gameObject.activeInHierarchy)
            {
                problems.Add("Bot の行の場所が非表示になっています: " + PathOf(rowsRoot));
            }

            CheckTransform(rowsRoot, YakimaTankResetPanelPlacement.VehicleRowsPosition, Vector3.one, problems);
            if (settings.Count != 1)
            {
                return problems;
            }

            int count = settings[0].rows?.Length ?? 0;
            if (count == 0)
            {
                problems.Add("Bot の設定の受付に、行がありません: " + PathOf(settings[0].transform));
                return problems;
            }

            if (expectedRows.HasValue && count != expectedRows.Value)
            {
                problems.Add($"Bot の行が {count} 行で、配置枠の {expectedRows.Value} 台と合いません。行を作り直すには、{PathOf(rowsRoot)} の下を空にしてください。");
            }

            Compare(rowsRoot, Plan(count, HasDrivers(rowsRoot)), problems);
            if (problems.Count == 0)
            {
                CheckWiring(rowsRoot, settings[0], problems);
            }

            return problems;
        }

        /// <summary>設定の受付が、シーンの一覧とリセットの受付を指し、行ごとの配置枠の情報がそろっているか。設定の受付がなければ何も見ない。</summary>
        internal static void CheckReferences(Scene scene, List<YakimaTankVehicleRegistry> registries, List<YakimaTankResetController> controllers, List<string> problems)
        {
            foreach (BotSettings settings in YakimaTankSceneRegistry.FindBotModeSettings(scene))
            {
                string where = PathOf(settings.transform);
                if (settings.registry == null || registries.Count == 0 || settings.registry != registries[0])
                {
                    problems.Add("Bot の設定の受付が、シーンの車両の一覧を指していません: " + where);
                    continue;
                }

                if (settings.resetController == null || !controllers.Contains(settings.resetController))
                {
                    problems.Add("Bot の設定の受付が、全車両リセットの受付を指していません: " + where);
                }

                int count = settings.registry.vehicles?.Length ?? 0;
                if ((settings.rows?.Length ?? 0) != count || (settings.slotNames?.Length ?? 0) != count || (settings.teamIds?.Length ?? 0) != count ||
                    (settings.displayNames?.Length ?? 0) != count)
                {
                    problems.Add($"Bot の行か配置枠の情報の数が、車両の一覧の {count} 台と合いません。車両を元の台数に戻すか、{YakimaTankResetPanelPlacement.VehicleRowsName} の下を空にしてください: {where}");
                    continue;
                }

                for (int index = 0; index < count; index++)
                {
                    if (string.IsNullOrEmpty(settings.slotNames[index]) || !IsTeam(settings.teamIds[index]))
                    {
                        problems.Add($"Bot の {index + 1} 行目の車両に対応する配置枠が分かりません。フィールドの更新をやり直してください: {where}");
                    }
                }

                foreach (string slot in Repeated(settings.slotNames.Where(s => !string.IsNullOrEmpty(s))))
                {
                    problems.Add($"Bot の行の配置枠「{slot}」が重複しています: {where}");
                }
            }
        }

        private static void CheckWiring(Transform rowsRoot, BotSettings settings, List<string> problems)
        {
            CheckSync(settings, problems);
            for (int index = 0; index < settings.rows.Length; index++)
            {
                var row = rowsRoot.Find(RowName(index)).GetComponent<YakimaTankBotPanelRow>();
                string where = PathOf(row.transform);
                CheckSync(row, problems);
                if (settings.rows[index] != row || row.settings != settings || row.vehicleIndex != index)
                {
                    problems.Add($"Bot の {index + 1} 行目の参照か番号が違います: {where}");
                }

                if (row.identityText != TextOf(row, IdentityName) || row.healthText != TextOf(row, HealthName) || row.controlText != TextOf(row, ControlName) ||
                    row.requestText != TextOf(row, RequestName))
                {
                    problems.Add("Bot の行の文字の参照が違います: " + where);
                }

                Transform driverHolder = row.transform.Find(DriverName);
                if (driverHolder != null)
                {
                    var driver = driverHolder.GetComponent<YakimaTankBotDriver>();
                    CheckSync(driver, problems);
                    if (driver.settings != settings || driver.vehicleIndex != index)
                    {
                        problems.Add("Bot の部品の設定の参照か番号が違います: " + PathOf(driverHolder));
                    }
                }

                if (row.buttons == null || row.buttons.Length != ButtonsPerRow)
                {
                    problems.Add($"Bot の行のボタンが {ButtonsPerRow} 個ではありません: {where}");
                    continue;
                }

                for (int mode = 0; mode < ButtonsPerRow; mode++)
                {
                    Transform holder = row.transform.Find(ButtonPrefix + mode);
                    var button = holder.GetComponent<YakimaTankBotModeButton>();
                    CheckSync(button, problems);
                    if (row.buttons[mode] != button || button.row != row || button.mode != mode || button.labelText != TextOf(button, LabelName) ||
                        button.normalFace != holder.Find(NormalFaceName).gameObject || button.selectedFace != holder.Find(SelectedFaceName).gameObject ||
                        button.pendingFace != holder.Find(PendingFaceName).gameObject)
                    {
                        problems.Add("Bot のボタンの参照かモードが違います: " + PathOf(holder));
                    }
                }
            }
        }

        private static void CheckSync(UdonSharpBehaviour behaviour, List<string> problems)
        {
            if (YakimaTankSetupService.TryGetSyncType(behaviour.GetType(), out Networking.SyncType expected) &&
                UdonSharpEditorUtility.GetBackingUdonBehaviour(behaviour).SyncMethod != expected)
            {
                problems.Add($"Bot の部品の同期方式が {expected} ではありません: {PathOf(behaviour.transform)}");
            }
        }

        /// <summary>parent の子が、計画の部品とちょうど同じか。色とフォントは見ない（見た目の調整で更新を止めないため）。</summary>
        private static void Compare(Transform parent, List<Part> parts, List<string> problems)
        {
            foreach (Transform child in parent)
            {
                if (parts.All(p => p.Name != child.name))
                {
                    problems.Add("Bot の行に、管理外の子があります: " + PathOf(child));
                }
            }

            foreach (Part part in parts)
            {
                List<Transform> found = parent.Cast<Transform>().Where(t => t.name == part.Name).ToList();
                if (found.Count != 1)
                {
                    problems.Add($"Bot の行の部品が {found.Count} 個あります（1 つのはずです）: {PathOf(parent)}/{part.Name}");
                    continue;
                }

                Transform target = found[0];
                if (!part.IsFace && !target.gameObject.activeSelf)
                {
                    problems.Add("Bot の行の部品が非表示になっています: " + PathOf(target));
                }

                Vector3 scale = part.Kind == PartKind.Box ? part.Size : part.Kind == PartKind.Label ? Vector3.one * YakimaTankResetPanelPlacement.CanvasScale : Vector3.one;
                CheckTransform(target, part.Position, scale, problems);
                CheckComponents(target, part, problems);
                if (part.Kind == PartKind.Label)
                {
                    CheckLabel(target, part, problems);
                }
                else
                {
                    Compare(target, part.Children, problems);
                }
            }
        }

        private static void CheckTransform(Transform target, Vector3 position, Vector3 scale, List<string> problems)
        {
            if (Vector3.Distance(target.localPosition, position) > PositionTolerance || Vector3.Distance(target.localScale, scale) > PositionTolerance ||
                Quaternion.Angle(target.localRotation, Quaternion.identity) > AngleTolerance)
            {
                problems.Add("Bot の行の部品の位置・向き・大きさが手で変えられています: " + PathOf(target));
            }
        }

        private static void CheckComponents(Transform target, Part part, List<string> problems)
        {
            var expected = new List<Type>();
            if (part.Kind == PartKind.Box)
            {
                expected.Add(typeof(MeshFilter));
                expected.Add(typeof(MeshRenderer));
            }
            else if (part.Kind == PartKind.Label)
            {
                expected.Add(typeof(Canvas));
            }

            if (part.Collider.HasValue)
            {
                expected.Add(typeof(BoxCollider));
            }

            if (part.Behaviour != null)
            {
                expected.Add(typeof(UdonBehaviour));
                expected.Add(part.Behaviour);
            }

            CheckTypes(target, expected, problems);
            var box = target.GetComponent<BoxCollider>();
            if (part.Collider.HasValue && box != null && (!box.enabled || box.isTrigger || Vector3.Distance(box.size, part.Collider.Value) > PositionTolerance ||
                                                          box.center.magnitude > PositionTolerance))
            {
                problems.Add("Bot のボタンの押す範囲が手で変えられています: " + PathOf(target));
            }
        }

        /// <summary>Play 中は見ない。ClientSim が、Udon のある GameObject に自分の部品を足すため。</summary>
        private static void CheckTypes(Transform target, List<Type> expected, List<string> problems)
        {
            if (EditorApplication.isPlaying)
            {
                return;
            }

            List<string> actual = target.GetComponents<Component>().Where(c => !(c is Transform)).Select(c => c == null ? "(壊れた部品)" : c.GetType().Name).OrderBy(n => n).ToList();
            if (!actual.SequenceEqual(expected.Select(t => t.Name).OrderBy(n => n)))
            {
                problems.Add($"Bot の行の部品のコンポーネント（{string.Join(", ", actual)}）が、生成した物と違います: {PathOf(target)}");
            }
        }

        private static void CheckLabel(Transform target, Part part, List<string> problems)
        {
            Transform text = target.childCount == 1 ? target.GetChild(0) : null;
            var rect = target as RectTransform;
            if (text == null || text.name != "Text" || !text.gameObject.activeSelf || rect == null)
            {
                problems.Add("Bot の行の文字の部品が欠けているか、増えているか、非表示になっています: " + PathOf(target));
                return;
            }

            CheckTypes(text, new List<Type> { typeof(CanvasRenderer), typeof(Text) }, problems);
            if (Vector2.Distance(rect.sizeDelta * YakimaTankResetPanelPlacement.CanvasScale, part.Size) > PositionTolerance)
            {
                problems.Add("Bot の行の文字の範囲が手で変えられています: " + PathOf(target));
            }
        }

        // ---- パネルの場所 ----

        private static List<Transform> FindPanels(Scene scene)
        {
            return scene.GetRootGameObjects().Where(g => g.name == YakimaTankScenePlacement.RootName)
                .SelectMany(g => g.transform.Cast<Transform>()).Where(t => t.name == YakimaTankResetPanelPlacement.PanelName).ToList();
        }

        private static Transform FindPanel(Scene scene, out string problem)
        {
            problem = null;
            List<Transform> panels = FindPanels(scene);
            if (panels.Count != 1)
            {
                problem = $"全車両リセットのパネルが {panels.Count} 枚あります（1 枚のはずです）。";
                return null;
            }

            return panels[0];
        }

        private static Transform FindRowsRoot(Scene scene, out string problem)
        {
            Transform panel = FindPanel(scene, out problem);
            if (panel == null)
            {
                return null;
            }

            List<Transform> found = panel.Cast<Transform>().Where(t => t.name == YakimaTankResetPanelPlacement.VehicleRowsName).ToList();
            if (found.Count != 1)
            {
                problem = $"パネルの {YakimaTankResetPanelPlacement.VehicleRowsName} が {found.Count} 個あります（1 つのはずです）。";
                return null;
            }

            return found[0];
        }

        private static string PathOf(Transform node)
        {
            return YakimaTankModelPaths.GetPath(node, null);
        }
    }
}
