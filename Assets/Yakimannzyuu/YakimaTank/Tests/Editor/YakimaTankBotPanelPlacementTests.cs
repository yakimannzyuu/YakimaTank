using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UdonSharp;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using VRC.SDK3.Components;
using VRC.SDKBase;
using VRC.Udon;
using Bot = Yakimannzyuu.YakimaTank.YakimaTankBotModeSettings;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>管理パネルの Bot の行の生成・更新・確かめ（#6 P1-3）。</summary>
    public class YakimaTankBotPanelPlacementTests
    {
        private TestWorkspace _workspace;
        private YakimaTankSetupSettingsV0_8 _a;
        private YakimaTankSetupSettingsV0_8 _b;
        private Scene _scene;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _a = _workspace.CreateSettings(_workspace.CreateModel());
            _b = _workspace.CreateSettings(_a.modelPrefab, "Second");
            _b.outputPrefabPath = _a.outputPrefabPath;
            Assert.That(YakimaTankSetupService.Generate(_a).Succeeded, Is.True);

            _scene = TestWorkspace.OpenEmptyScene();
            var world = new GameObject("VRCWorld");
            Transform spawn = new GameObject("Spawn").transform;
            spawn.SetParent(world.transform, false);
            world.AddComponent<VRCSceneDescriptor>().spawns = new[] { spawn };
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            // 置いた部品のある間に UdonSharp の遅れた処理を走らせてから、シーンを置き換える。
            yield return TestWorkspace.WaitForDelayCalls();
            TestWorkspace.OpenEmptyScene();
            _workspace.Dispose();
        }

        /// <summary>両軍に分けた count 台の枠。名前はチームを表さない（名前からの推測を見つけるため）。</summary>
        private static YakimaTankFieldLayout Layout(int count)
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            layout.Slots.Clear();
            for (int index = 0; index < count; index++)
            {
                bool a = index % 2 == 0;
                layout.Slots.Add(new YakimaTankFieldSlot
                {
                    Name = "S" + (char)('P' + index), Team = a ? YakimaTankFieldTeam.A : YakimaTankFieldTeam.B,
                    Position = new Vector2(-30f + index * 10f, a ? -48f : 48f), Yaw = a ? 0f : 180f
                });
            }

            return layout;
        }

        private PlacementResult PlaceVehicles(YakimaTankFieldLayout layout)
        {
            FieldPlacementResult field = YakimaTankFieldPlacement.Ensure(_scene);
            Assert.That(field.Succeeded, Is.True, field.Error);
            PlacementResult placed = YakimaTankScenePlacement.PlaceFieldVehicles(_a, _b, _scene, layout);
            Assert.That(placed.Succeeded, Is.True, placed.Error);
            return placed;
        }

        /// <summary>開発ワールドの更新と同じ順で全部を置く。changes には、この更新で変えた所が入る。</summary>
        private BotPanelResult UpdateWorld(YakimaTankFieldLayout layout, List<string> changes = null)
        {
            PlacementResult placed = PlaceVehicles(layout);
            ResetPanelResult reset = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(reset.Succeeded, Is.True, reset.Error);
            BotPanelResult bot = YakimaTankBotPanelPlacement.Ensure(_scene, placed);
            Assert.That(bot.Succeeded, Is.True, bot.Error);
            placed.CommitFieldSettings();
            changes?.AddRange(placed.Changes.Concat(reset.Changes).Concat(bot.Changes));
            return bot;
        }

        private Bot Settings()
        {
            return YakimaTankSceneRegistry.FindBotModeSettings(_scene).Single();
        }

        private Transform Panel()
        {
            return _scene.GetRootGameObjects().Single(g => g.name == YakimaTankScenePlacement.RootName).transform.Find(YakimaTankResetPanelPlacement.PanelName);
        }

        private Transform Rows()
        {
            return Panel().Find(YakimaTankResetPanelPlacement.VehicleRowsName);
        }

        private static YakimaTankBotDriver Driver(YakimaTankBotPanelRow row)
        {
            return row.transform.Find(YakimaTankBotPanelPlacement.DriverName).GetComponent<YakimaTankBotDriver>();
        }

        private string PanelSnapshot()
        {
            return string.Join("\n", Panel().GetComponentsInChildren<Transform>(true).Select(t =>
                YakimaTankModelPaths.GetPath(t, null) + t.localPosition.ToString("F4") + t.localScale.ToString("F4") + t.gameObject.activeSelf + t.GetComponents<Component>().Length));
        }

        private static object UdonValue(UdonSharpBehaviour behaviour, string name)
        {
            UdonBehaviour udon = UdonSharpEditorUtility.GetBackingUdonBehaviour(behaviour);
            Assert.That(udon.publicVariables.TryGetVariableValue(name, out object value), Is.True, behaviour.name + " の Udon に " + name + " がない");
            return value;
        }

        /// <summary>U# の側の参照と、保存された Udon の側の参照が同じ物を指す。</summary>
        private static void AssertUdon(UdonSharpBehaviour behaviour, string name, object expected, string when)
        {
            object ToUdon(object value) => value is UdonSharpBehaviour u ? UdonSharpEditorUtility.GetBackingUdonBehaviour(u) : value;
            object actual = UdonValue(behaviour, name);
            if (expected is Array items)
            {
                Assert.That(((Array)actual).Cast<object>(), Is.EqualTo(items.Cast<object>().Select(ToUdon)), $"{when}：{behaviour.name} の Udon の {name}");
            }
            else
            {
                Assert.That(actual, Is.EqualTo(ToUdon(expected)), $"{when}：{behaviour.name} の Udon の {name}");
            }
        }

        private static Networking.SyncType SyncOf(UdonSharpBehaviour behaviour)
        {
            return UdonSharpEditorUtility.GetBackingUdonBehaviour(behaviour).SyncMethod;
        }

        /// <summary>パネル・受付・行・ボタンの数と、枠との対応、全部の参照、押す当たり判定、同期方式。</summary>
        private void AssertBotPanel(YakimaTankFieldLayout layout, string when)
        {
            int count = layout.Slots.Count;
            YakimaTankVehicleRegistry registry = YakimaTankSceneRegistry.FindRegistries(_scene).Single();
            YakimaTankResetController reset = YakimaTankSceneRegistry.FindResetControllers(_scene).Single();
            Bot settings = Settings();
            Assert.That(settings.gameObject, Is.Not.SameAs(reset.gameObject), when + "：設定の受付がリセットのボタンと同じ GameObject");
            Assert.That(YakimaTankSceneRegistry.FindBotRows(_scene), Is.EqualTo(settings.rows), when + "：行");
            Assert.That(settings.rows, Has.Length.EqualTo(count), when + "：行の数");
            Assert.That(YakimaTankSceneRegistry.FindBotButtons(_scene), Has.Count.EqualTo(count * 3), when + "：ボタンの数");
            Assert.That(settings.registry, Is.SameAs(registry), when);
            Assert.That(settings.resetController, Is.SameAs(reset), when);
            Assert.That(SyncOf(settings), Is.EqualTo(Networking.SyncType.Manual), when);
            foreach (string name in new[] { nameof(Bot.registry), nameof(Bot.resetController), nameof(Bot.rows), nameof(Bot.slotNames), nameof(Bot.teamIds), nameof(Bot.displayNames) })
            {
                AssertUdon(settings, name, typeof(Bot).GetField(name).GetValue(settings), when);
            }

            Transform field = _scene.GetRootGameObjects().Single(g => g.name == YakimaTankScenePlacement.RootName).transform.Find(YakimaTankFieldPlacement.FieldName);
            for (int index = 0; index < count; index++)
            {
                // 枠は、車両が実際に立っている位置から引く。
                Vector3 at = field.InverseTransformPoint(registry.vehicles[index].transform.position);
                YakimaTankFieldSlot slot = layout.Slots.Single(s => Vector2.Distance(s.Position, new Vector2(at.x, at.z)) < 0.001f);
                Assert.That(settings.slotNames[index], Is.EqualTo(slot.Name), $"{when}：{index + 1} 行目の枠");
                Assert.That(settings.teamIds[index], Is.EqualTo(slot.Team == YakimaTankFieldTeam.A ? 0 : 1), $"{when}：{index + 1} 行目のチーム");
                string prefab = PrefabUtility.GetCorrespondingObjectFromSource(registry.vehicles[index].gameObject).transform.root.name;
                Assert.That(settings.displayNames[index], Is.EqualTo(prefab), $"{when}：{index + 1} 行目の車両の名前");

                YakimaTankBotPanelRow row = settings.rows[index];
                Assert.That(row.settings, Is.SameAs(settings), when);
                Assert.That(row.vehicleIndex, Is.EqualTo(index), when);
                Assert.That(SyncOf(row), Is.EqualTo(Networking.SyncType.None), when);
                foreach (string name in new[] { "settings", "vehicleIndex", "identityText", "healthText", "controlText", "requestText", "buttons" })
                {
                    object value = typeof(YakimaTankBotPanelRow).GetField(name).GetValue(row);
                    Assert.That(value, Is.Not.Null, $"{when}：{row.name} の {name}");
                    AssertUdon(row, name, value, when);
                }

                YakimaTankBotDriver driver = Driver(row);
                Assert.That(driver.settings, Is.SameAs(settings), when);
                Assert.That(driver.vehicleIndex, Is.EqualTo(index), when);
                Assert.That(SyncOf(driver), Is.EqualTo(Networking.SyncType.None), when + "：Bot の部品の同期方式");
                AssertUdon(driver, "settings", settings, when);
                AssertUdon(driver, "vehicleIndex", index, when);

                Vector3[] route = YakimaTankFieldPatrol.Plan(layout, slot, out int loopStart).Select(p => field.TransformPoint(YakimaTankFieldLayout.At(p, 0f))).ToArray();
                Assert.That(route, Is.Not.Empty, when);
                Assert.That(YakimaTankBotPanelPlacement.SameRoute(driver, route, loopStart), Is.True, $"{when}：{index + 1} 行目の巡回の経路が、車両の枠の経路と違う");
                AssertUdon(driver, "route", driver.route, when);
                AssertUdon(driver, "routeLoopStart", loopStart, when);

                for (int mode = 0; mode < 3; mode++)
                {
                    YakimaTankBotModeButton button = row.buttons[mode];
                    Assert.That(button.mode, Is.EqualTo(mode), when);
                    Assert.That(SyncOf(button), Is.EqualTo(Networking.SyncType.None), when);
                    Assert.That(button.GetComponentsInChildren<Collider>(true), Is.EqualTo(new[] { button.GetComponent<BoxCollider>() }), when + "：ボタンの当たり判定");
                    foreach (string name in new[] { "row", "mode", "normalFace", "selectedFace", "pendingFace", "labelText" })
                    {
                        AssertUdon(button, name, typeof(YakimaTankBotModeButton).GetField(name).GetValue(button), when);
                    }
                }
            }

            Assert.That(Panel().GetComponentsInChildren<Collider>(true), Has.Length.EqualTo(1 + count * 3), when + "：当たり判定は共通の 1 個とボタンだけ");
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, when + "：確かめ");
        }

        [UnityTest]
        public IEnumerator 台数だけの行と3倍のボタンを置き保存と再読込の後も参照が一致し更新を2回しても変えず保存も要らない([Values(2, 6, 7)] int count)
        {
            YakimaTankFieldLayout layout = Layout(count);
            Assert.That(UpdateWorld(layout).Created, Is.True);
            AssertBotPanel(layout, "置いた直後");

            string path = _workspace.Folder + "/Bot.unity";
            string[] settings = { AssetDatabase.GetAssetPath(_a), AssetDatabase.GetAssetPath(_b) };
            Assert.That(EditorSceneManager.SaveScene(_scene, path), Is.True);
            string saved = TestWorkspace.Hash(path);
            for (int round = 1; round <= 2; round++)
            {
                yield return TestWorkspace.WaitForDelayCalls();
                _scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                _a = AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(settings[0]);
                _b = AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(settings[1]);
                AssertBotPanel(layout, $"再読込 {round} 回目");

                var changes = new List<string>();
                BotPanelResult again = UpdateWorld(layout, changes);
                Assert.That(again.Created, Is.False);
                Assert.That(changes, Is.Empty, $"更新 {round} 回目に書き換えた");
                Assert.That(_scene.isDirty, Is.False, $"更新 {round} 回目に保存が要るようになった");
                AssertBotPanel(layout, $"更新 {round} 回目");
            }

            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(saved), "シーンのファイルが変わった");
        }

        [Test]
        public void 行のない英字の旧パネルは共通操作欄と受付をそのまま使って行を足し文字だけを日本語にする()
        {
            YakimaTankFieldLayout layout = Layout(2);
            PlacementResult placed = PlaceVehicles(layout);
            YakimaTankResetController reset = YakimaTankResetPanelPlacement.Ensure(_scene).Controller;
            Component label = TextIn(reset.transform);
            SetText(label, YakimaTankResetPanelPlacement.OldButtonLabel);
            SetText((Component)new SerializedObject(reset).FindProperty("statusText").objectReferenceValue, "SYNCING");
            string before = PanelSnapshot();
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, "行のない旧パネルを確かめで止めた");

            ResetPanelResult upgraded = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(upgraded.Succeeded, Is.True, upgraded.Error);
            Assert.That(upgraded.Created, Is.False);
            Assert.That(upgraded.Controller, Is.SameAs(reset), "受付を作り直した");
            Assert.That(GetText(label), Is.EqualTo("全車両リセット"));
            Assert.That(GetText((Component)new SerializedObject(reset).FindProperty("statusText").objectReferenceValue), Does.Contain("同期待ち"));
            Assert.That(PanelSnapshot(), Is.EqualTo(before), "共通操作欄の位置か部品が変わった");

            BotPanelResult bot = YakimaTankBotPanelPlacement.Ensure(_scene, placed);
            Assert.That(bot.Succeeded, Is.True, bot.Error);
            Assert.That(bot.Created, Is.True);
            Assert.That(PanelSnapshot().Split('\n').Where(line => !line.Contains(YakimaTankResetPanelPlacement.VehicleRowsName)),
                Is.EqualTo(before.Split('\n').Where(line => !line.Contains(YakimaTankResetPanelPlacement.VehicleRowsName))), "共通操作欄の位置か部品が変わった");
            AssertBotPanel(layout, "旧パネルの更新");
        }

        /// <summary>
        /// 前の版の行は、部品を足す前の形をそのまま作れないので、置いた行から Bot の部品を消して作る。
        /// 消した部品には U# の遅れた処理が触れるので、先に走らせておく。
        /// </summary>
        [UnityTest]
        public IEnumerator Botの部品のない前の版の行は普通の確かめを通し更新で行を作り直さずに部品だけを足し一部だけの欠けは止める()
        {
            YakimaTankFieldLayout layout = Layout(2);
            Bot settings = UpdateWorld(layout).Settings;
            YakimaTankBotPanelRow[] rows = settings.rows.ToArray();
            string complete = PanelSnapshot();
            yield return TestWorkspace.WaitForDelayCalls();

            Object.DestroyImmediate(Driver(rows[0]).gameObject);
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("0 個") && p.Contains(YakimaTankBotPanelPlacement.DriverName)), Is.True, "一部だけの欠け");
            PlacementResult partial = YakimaTankScenePlacement.PlaceFieldVehicles(_a, _b, _scene, layout);
            Assert.That(partial.Succeeded, Is.False, "一部だけの欠けを配置の前に通した");

            Object.DestroyImmediate(Driver(rows[1]).gameObject);
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, "前の版の行を普通の確かめで止めた");
            PlacementResult placed = PlaceVehicles(layout);
            Assert.That(YakimaTankSceneRegistry.CheckBotField(_scene, placed.FieldVehicles), Is.Not.Empty, "Bot の部品のないフィールドを完成とした");

            BotPanelResult upgraded = YakimaTankBotPanelPlacement.Ensure(_scene, placed);
            Assert.That(upgraded.Succeeded, Is.True, upgraded.Error);
            Assert.That(upgraded.Created, Is.False, "行を作り直した");
            Assert.That(upgraded.Settings, Is.SameAs(settings));
            Assert.That(settings.rows, Is.EqualTo(rows), "行を作り直した");
            Assert.That(PanelSnapshot(), Is.EqualTo(complete), "新しく置いた形と違う");
            AssertBotPanel(layout, "前の版の行の更新");
            Assert.That(YakimaTankBotPanelPlacement.Ensure(_scene, placed).Changes, Is.Empty, "2 回目に書き換えた");
        }

        /// <summary>文字の型（UI）は、このテストのアセンブリから参照しないので、名前とシリアライズの値で扱う。</summary>
        private static Component TextIn(Transform root)
        {
            return root.GetComponentsInChildren<Component>(true).Single(c => c.GetType().Name == "Text");
        }

        private static string GetText(Component text)
        {
            return new SerializedObject(text).FindProperty("m_Text").stringValue;
        }

        private static void SetText(Component text, string value)
        {
            var serialized = new SerializedObject(text);
            serialized.FindProperty("m_Text").stringValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        [Test]
        public void 登録順か対応情報の順が変わっても車両の参照で枠とチームを合わせる()
        {
            YakimaTankFieldLayout layout = Layout(6);
            PlacementResult placed = PlaceVehicles(layout);
            Assert.That(YakimaTankResetPanelPlacement.Ensure(_scene).Succeeded, Is.True);
            placed.FieldVehicles.Reverse();
            BotPanelResult bot = YakimaTankBotPanelPlacement.Ensure(_scene, placed);
            Assert.That(bot.Succeeded, Is.True, bot.Error);
            AssertBotPanel(layout, "対応情報が逆順");
            placed.CommitFieldSettings();

            YakimaTankVehicleRegistry registry = YakimaTankSceneRegistry.FindRegistries(_scene).Single();
            YakimaTankVehicleSync first = registry.vehicles[0];
            Holder(first).SetSiblingIndex(3);
            YakimaTankSceneRegistry.Update(_scene);
            Assert.That(Array.IndexOf(registry.vehicles, first), Is.EqualTo(3), "登録順が変わっていない（判定にならない）");
            AssertBotPanel(layout, "登録順が変わった");

            var changes = new List<string>();
            UpdateWorld(layout, changes);
            Assert.That(Array.IndexOf(registry.vehicles, first), Is.EqualTo(0), "枠の順に戻っていない（判定にならない）");
            AssertBotPanel(layout, "枠の順へ戻した");
        }

        private static Transform Holder(YakimaTankVehicleSync sync)
        {
            Transform holder = sync.transform;
            while (holder.parent.name != YakimaTankScenePlacement.RootName)
            {
                holder = holder.parent;
            }

            return holder;
        }

        [Test]
        public void 車両を置き直すと同じ行が新しい車両を引き枠の分からない置き換えは確かめで止める()
        {
            YakimaTankFieldLayout layout = Layout(6);
            Bot settings = UpdateWorld(layout).Settings;
            YakimaTankBotPanelRow[] rows = settings.rows.ToArray();
            YakimaTankVehicleRegistry registry = settings.registry;
            YakimaTankVehicleSync old = registry.vehicles[2];
            Object.DestroyImmediate(Holder(old).gameObject);

            PlacementResult placed = YakimaTankScenePlacement.PlaceFieldVehicles(_a, _b, _scene, layout);
            Assert.That(placed.Succeeded, Is.True, placed.Error);
            Assert.That(registry.vehicles[2] != null, Is.True);
            Assert.That(settings.rows, Is.EqualTo(rows), "行を作り直した");
            AssertBotPanel(layout, "車両を置き直した");

            // 一覧だけの更新は、新しい車両の枠を知らない。番号が同じでも、前の枠の名前を残さない。
            Object.DestroyImmediate(Holder(registry.vehicles[5]).gameObject);
            var vehicle = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(_a.outputPrefabPath), _scene);
            vehicle.transform.position = new Vector3(0f, 1f, 0f);
            YakimaTankSceneRegistry.Update(_scene);
            Assert.That(registry.vehicles, Has.Length.EqualTo(6), "台数が変わった（判定にならない）");
            Assert.That(settings.teamIds.Count(t => t == Bot.TeamUnknown), Is.EqualTo(1));
            Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains("対応する配置枠が分かりません")), Is.True);
        }

        [Test]
        public void 対応情報の重複と未知のチームと一覧にない車両は何も置かずに止める()
        {
            PlacementResult placed = PlaceVehicles(Layout(2));
            Assert.That(YakimaTankResetPanelPlacement.Ensure(_scene).Succeeded, Is.True);
            string before = PanelSnapshot();
            YakimaTankFieldVehicleInfo info = placed.FieldVehicles[1];
            YakimaTankFieldVehicleInfo other = placed.FieldVehicles[0];

            void Stops(Action change, Action restore, string reason)
            {
                change();
                BotPanelResult result = YakimaTankBotPanelPlacement.Ensure(_scene, placed);
                restore();
                Assert.That(result.Succeeded, Is.False, reason + " を通した");
                Assert.That(result.Error, Does.Contain(reason).And.Contain("変えずに止めました"));
                Assert.That(PanelSnapshot(), Is.EqualTo(before), reason + " で部品が残った");
            }

            string slot = info.SlotName;
            Stops(() => info.SlotName = other.SlotName, () => info.SlotName = slot, "配置枠が重複");
            string id = info.PlacementId;
            YakimaTankVehicleSync sync = info.VehicleSync;
            int team = info.TeamId;
            Stops(() => info.PlacementId = other.PlacementId, () => info.PlacementId = id, "配置 ID が重複");
            Stops(() => info.VehicleSync = other.VehicleSync, () => info.VehicleSync = sync, "車両が重複");
            Stops(() => info.TeamId = Bot.TeamUnknown, () => info.TeamId = team, "チームが分かりません");
            Stops(() => info.VehicleSync = null, () => info.VehicleSync = sync, "一覧にありません");
            Stops(() => placed.FieldVehicles.Remove(info), () => placed.FieldVehicles.Add(info), "対応する配置枠が分かりません");
            Assert.That(YakimaTankBotPanelPlacement.Ensure(_scene, placed).Succeeded, Is.True, "直した後に通らない");
        }

        [Test]
        public void 手の変更と管理外の子と非表示と余分な受付は配置の前の確かめで見つけて何も変えずに止める()
        {
            YakimaTankFieldLayout layout = Layout(2);
            Bot settings = UpdateWorld(layout).Settings;
            YakimaTankBotPanelRow row = settings.rows[1];
            YakimaTankBotModeButton button = row.buttons[1];

            void Stops(Action change, Action restore, string reason)
            {
                change();
                string before = PanelSnapshot();
                Assert.That(YakimaTankSceneRegistry.Check(_scene).Any(p => p.Contains(reason)), Is.True, reason + " を一覧の確かめで見つけない");
                PlacementResult placed = YakimaTankScenePlacement.PlaceFieldVehicles(_a, _b, _scene, layout);
                Assert.That(placed.Succeeded, Is.False, reason + " を通した");
                Assert.That(placed.Conflicts.Any(c => c.Contains(reason)), Is.True, string.Join(" / ", placed.Conflicts));
                Assert.That(placed.Changes, Is.Empty, reason + " で配置を変えた");
                Assert.That(PanelSnapshot(), Is.EqualTo(before), reason + " で行を変えた");
                restore();
                Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, reason + " を戻した後（判定にならない）");
            }

            Vector3 position = button.transform.localPosition;
            Stops(() => button.transform.localPosition += Vector3.right * 0.1f, () => button.transform.localPosition = position, "手で変えられています");
            Stops(() => row.gameObject.SetActive(false), () => row.gameObject.SetActive(true), "非表示");
            Stops(() => Rows().gameObject.SetActive(false), () => Rows().gameObject.SetActive(true), "非表示");
            GameObject extra = null;
            Stops(() => (extra = new GameObject("Extra")).transform.SetParent(row.transform, false), () => Object.DestroyImmediate(extra), "管理外の子");
            BoxCollider collider = null;
            Stops(() => collider = row.transform.Find("Identity/Text").gameObject.AddComponent<BoxCollider>(), () => Object.DestroyImmediate(collider), "コンポーネント");
            Stops(() => button.mode = 2, () => button.mode = 1, "モードが違います");
            Stops(() => row.vehicleIndex = 0, () => row.vehicleIndex = 1, "番号が違います");
            YakimaTankBotDriver driver = Driver(row);
            Stops(() => driver.vehicleIndex = 0, () => driver.vehicleIndex = 1, "Bot の部品の設定の参照か番号が違います");
            Stops(() => driver.settings = null, () => driver.settings = settings, "Bot の部品の設定の参照か番号が違います");
            var health = row.healthText;
            Stops(() => row.healthText = row.controlText, () => row.healthText = health, "文字の参照が違います");
            UdonBehaviour udon = UdonSharpEditorUtility.GetBackingUdonBehaviour(button);
            Stops(() => udon.SyncMethod = Networking.SyncType.Manual, () => udon.SyncMethod = Networking.SyncType.None, "同期方式");
            Transform parent = button.transform.parent;
            int order = button.transform.GetSiblingIndex();
            Stops(() => button.transform.SetParent(Panel(), false), () =>
            {
                button.transform.SetParent(parent, false);
                button.transform.SetSiblingIndex(order);
            }, "パネルの外");

            // 足した受付は消さずに残す（U# の遅れた処理が、すぐ消した部品に触れて例外のログを出す）。
            var hidden = new GameObject("ExtraBot");
            UdonSharpUndo.AddComponent<Bot>(hidden);
            hidden.SetActive(false);
            PlacementResult repeated = YakimaTankScenePlacement.PlaceFieldVehicles(_a, _b, _scene, layout);
            Assert.That(repeated.Succeeded, Is.False, "非表示の余分な受付を通した");
            Assert.That(repeated.Conflicts.Any(c => c.Contains("2 個")), Is.True, string.Join(" / ", repeated.Conflicts));
            Assert.That(repeated.Changes, Is.Empty);
        }

        [Test]
        public void 欠けた行と重なった行は作り直さずに止め行の数が枠と違えば理由を出す()
        {
            YakimaTankFieldLayout layout = Layout(2);
            UpdateWorld(layout);
            PlacementResult more = YakimaTankScenePlacement.PlaceFieldVehicles(_a, _b, _scene, Layout(6));
            Assert.That(more.Succeeded, Is.False);
            Assert.That(more.Conflicts.Any(c => c.Contains("2 行") && c.Contains("6 台")), Is.True, string.Join(" / ", more.Conflicts));
            Assert.That(YakimaTankSceneRegistry.FindVehicles(_scene), Has.Count.EqualTo(2), "止めたのに車両を足した");

            Transform row = Rows().Find(YakimaTankBotPanelPlacement.RowName(1));
            row.name = YakimaTankBotPanelPlacement.RowName(0);
            PlacementResult repeated = YakimaTankScenePlacement.PlaceFieldVehicles(_a, _b, _scene, layout);
            Assert.That(repeated.Conflicts.Any(c => c.Contains("2 個")), Is.True, "重なった行：" + string.Join(" / ", repeated.Conflicts));
            Assert.That(repeated.Conflicts.Any(c => c.Contains("0 個")), Is.True, "欠けた行：" + string.Join(" / ", repeated.Conflicts));
        }

        [Test]
        public void Botのないシーンは普通の確かめを通りフィールドの最後の確かめでは止まる()
        {
            PlacementResult placed = PlaceVehicles(Layout(2));
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, "パネルもない");
            Assert.That(YakimaTankResetPanelPlacement.Ensure(_scene).Succeeded, Is.True);
            Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, "行がない");
            Assert.That(YakimaTankSceneRegistry.CheckBotField(_scene, placed.FieldVehicles), Is.Not.Empty, "行のないフィールドを完成とした");

            Assert.That(YakimaTankBotPanelPlacement.Ensure(_scene, placed).Succeeded, Is.True);
            Assert.That(YakimaTankSceneRegistry.CheckBotField(_scene, placed.FieldVehicles), Is.Empty);
            void Stops(Action change, Action restore, string message)
            {
                change();
                Assert.That(YakimaTankSceneRegistry.CheckBotField(_scene, placed.FieldVehicles), Is.Not.Empty, message + "を通した");
                restore();
                Assert.That(YakimaTankSceneRegistry.CheckBotField(_scene, placed.FieldVehicles), Is.Empty, message + "を戻した後（判定にならない）");
            }

            Bot settings = Settings();
            string slot = settings.slotNames[0];
            string display = settings.displayNames[0];
            Stops(() => settings.teamIds[0] = Bot.TeamB, () => settings.teamIds[0] = Bot.TeamA, "違うチーム");
            Stops(() => settings.slotNames[0] = "Other", () => settings.slotNames[0] = slot, "違う枠");
            Stops(() => settings.displayNames[0] = "Other", () => settings.displayNames[0] = display, "違う車両の名前");
            YakimaTankBotDriver driver = Driver(settings.rows[0]);
            Vector3[] route = driver.route;
            int loopStart = driver.routeLoopStart;
            Stops(() => driver.route = new Vector3[0], () => driver.route = route, "経路の欠け");
            Stops(() => driver.route = Driver(settings.rows[1]).route, () => driver.route = route, "ほかの枠の経路");
            Stops(() => driver.routeLoopStart = 0, () => driver.routeLoopStart = loopStart, "違う周回路の始まり");

            Transform button = settings.rows[0].buttons[2].transform;
            Transform row = button.parent;
            Scene elsewhere = EditorSceneManager.NewPreviewScene();
            Stops(() =>
            {
                button.SetParent(null, false);
                SceneManager.MoveGameObjectToScene(button.gameObject, elsewhere);
            }, () =>
            {
                SceneManager.MoveGameObjectToScene(button.gameObject, _scene);
                button.SetParent(row, false);
            }, "ボタンの欠け");
            EditorSceneManager.ClosePreviewScene(elsewhere);
        }

        [Test]
        public void 空の行の場所が動いているか隠れているか2つあれば車両にも触らずに止めBotを使わない確かめは通す()
        {
            YakimaTankFieldLayout layout = Layout(2);
            PlacementResult first = PlaceVehicles(layout);
            first.CommitFieldSettings();
            Assert.That(YakimaTankResetPanelPlacement.Ensure(_scene).Succeeded, Is.True);
            Transform rows = Rows();

            void Stops(Action change, Action restore, string reason)
            {
                change();
                string before = PanelSnapshot();
                Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty, reason + "：使わない行の場所で普通の確かめを止めた");
                PlacementResult placed = YakimaTankScenePlacement.PlaceFieldVehicles(_a, _b, _scene, layout);
                Assert.That(placed.Conflicts.Any(c => c.Contains(reason)), Is.True, reason + "：" + string.Join(" / ", placed.Conflicts));
                Assert.That(placed.Changes, Is.Empty);
                BotPanelResult bot = YakimaTankBotPanelPlacement.Ensure(_scene, first);
                Assert.That(bot.Succeeded, Is.False, reason);
                Assert.That(PanelSnapshot(), Is.EqualTo(before), reason + "：行を作った");
                restore();
            }

            Vector3 position = rows.localPosition;
            Stops(() => rows.localPosition += Vector3.up * 0.1f, () => rows.localPosition = position, "手で変えられています");
            Stops(() => rows.gameObject.SetActive(false), () => rows.gameObject.SetActive(true), "非表示");
            GameObject second = null;
            Stops(() => (second = new GameObject(YakimaTankResetPanelPlacement.VehicleRowsName)).transform.SetParent(Panel(), false), () => Object.DestroyImmediate(second), "2 個");
            Assert.That(YakimaTankBotPanelPlacement.Ensure(_scene, first).Succeeded, Is.True, "直した後に通らない");
        }

        [Test]
        public void 別のモデルの2設定でもチームと配置IDと行の対応を保つ()
        {
            _b = _workspace.CreateSettings(_workspace.CreateModel("OtherTank"), "Other");
            _b.outputPrefabPath = _workspace.Folder + "/Generated/OtherVehicle.prefab";
            Assert.That(YakimaTankSetupService.Generate(_b).Succeeded, Is.True);
            YakimaTankFieldLayout layout = Layout(6);
            Bot settings = UpdateWorld(layout).Settings;
            AssertBotPanel(layout, "別のモデル");
            Assert.That(settings.displayNames, Is.EqualTo(new[] { "Vehicle", "OtherVehicle", "Vehicle", "OtherVehicle", "Vehicle", "OtherVehicle" }));

            string[] ids = YakimaTankScenePlacement.PlaceFieldVehicles(_a, _b, _scene, layout).FieldVehicles.Select(v => v.PlacementId).ToArray();
            Assert.That(ids, Is.EqualTo(new[] { _a.placementId, _b.placementId, _a.placementId + "_SR", _b.placementId + "_SS", _a.placementId + "_ST", _b.placementId + "_SU" }));
        }

        [Test]
        public void 同梱フォントを上下段に使い既存パネルの標準フォントを更新する()
        {
            PlacementResult placed = PlaceVehicles(Layout(2));
            Assert.That(YakimaTankResetPanelPlacement.Ensure(_scene).Succeeded, Is.True);
            Assert.That(YakimaTankBotPanelPlacement.Ensure(_scene, placed).Succeeded, Is.True);

            Font bundled = YakimaTankResetPanelPlacement.LoadPanelFont();
            Assert.That(bundled, Is.Not.Null);
            Assert.That(AssetDatabase.GetAssetPath(bundled), Does.EndWith("/AsebiMin-Light.otf"));
            Transform panel = Panel();
            SerializedObject[] texts = panel.GetComponentsInChildren<Component>(true)
                .Where(component => component.GetType().Name == "Text")
                .Select(component => new SerializedObject(component))
                .ToArray();
            const string fontProperty = "m_FontData.m_Font";
            Assert.That(texts, Has.Length.EqualTo(2 + 2 * 7));
            Assert.That(texts.Select(text => text.FindProperty(fontProperty).objectReferenceValue), Is.All.SameAs(bundled));

            Font legacy = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            foreach (SerializedObject text in texts)
            {
                text.FindProperty(fontProperty).objectReferenceValue = legacy;
                text.ApplyModifiedPropertiesWithoutUndo();
            }

            ResetPanelResult reset = YakimaTankResetPanelPlacement.Ensure(_scene);
            Assert.That(reset.Succeeded, Is.True, reset.Error);
            Assert.That(reset.Created, Is.False);
            Assert.That(Panel(), Is.SameAs(panel));
            foreach (SerializedObject text in texts)
            {
                text.Update();
            }

            Assert.That(texts.Select(text => text.FindProperty(fontProperty).objectReferenceValue), Is.All.SameAs(bundled));
            Assert.That(YakimaTankBotPanelPlacement.Ensure(_scene, placed).Changes, Is.Empty);
        }

        [Test]
        public void 渡したフォントをパネルの全部の文字に入れ省けば今のフォントのままにする()
        {
            YakimaTankFieldLayout layout = Layout(2);
            PlacementResult placed = PlaceVehicles(layout);
            Assert.That(YakimaTankResetPanelPlacement.Ensure(_scene).Succeeded, Is.True);
            var font = new Font("PanelFont");
            try
            {
                Assert.That(YakimaTankBotPanelPlacement.Ensure(_scene, placed, font).Succeeded, Is.True);
                Component[] texts = Panel().GetComponentsInChildren<Component>(true).Where(c => c.GetType().Name == "Text").ToArray();
                Assert.That(texts, Has.Length.EqualTo(2 + 2 * 7), "文字の数（判定にならない）");
                Assert.That(YakimaTankBotPanelPlacement.Ensure(_scene, placed).Changes, Is.Empty);
                Assert.That(texts.Select(t => new SerializedObject(t).FindProperty("m_FontData.m_Font").objectReferenceValue), Is.All.SameAs(font));
            }
            finally
            {
                Object.DestroyImmediate(font);
            }
        }

        [Test]
        public void 広げた行の板は歩く道を塞がない()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            foreach (Vector2[] path in layout.WalkPaths)
            {
                for (int index = 0; index + 1 < path.Length; index++)
                {
                    for (float t = 0f; t <= 1f; t += 0.001f)
                    {
                        Vector2 offset = Vector2.Lerp(path[index], path[index + 1], t) - layout.Panel;
                        var outside = new Vector2(Mathf.Max(0f, Mathf.Abs(offset.x) - 0.1f), Mathf.Max(0f, Mathf.Abs(offset.y) - YakimaTankBotPanelPlacement.BoardWidth * 0.5f));
                        Assert.That(outside.magnitude, Is.GreaterThan(YakimaTankFieldLayout.PedestrianRadius));
                    }
                }
            }
        }
    }
}
