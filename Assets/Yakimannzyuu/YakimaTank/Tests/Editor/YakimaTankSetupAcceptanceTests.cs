using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using VRC.SDK3.Components;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;
using State = Yakimannzyuu.YakimaTank.Editor.YakimaTankOutputState;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>
    /// セットアップ画面の受入（#10 U9）。新規設定・差し替え・Play の保存・再生成・配置の更新を続けて通す。
    /// 生成・配置・保存は画面のメソッド、反映と差し替えは画面が使う計画を直接呼ぶ（反映先を一時フォルダにするため）。手順ごとの細かい条件は各手順の試験、見た目と操作感は人が確かめる。
    /// </summary>
    public sealed class YakimaTankSetupAcceptanceTests
    {
        private TestWorkspace _workspace;
        private Scene _scene;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _scene = TestWorkspace.OpenEmptyScene();
            GameObject floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(60f, 1f, 60f);
            var world = new GameObject("VRCWorld");
            world.transform.position = new Vector3(0f, 0f, -10f);
            world.AddComponent<VRCSceneDescriptor>().spawns = new[] { world.transform };
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            yield return TestWorkspace.WaitForDelayCalls();
            TestWorkspace.OpenEmptyScene();
            _workspace.Dispose();
        }

        [Test]
        public void 新しい設定から反映と生成と配置で置いた車両は輪の数と砲塔の階層が違うモデルへ替えて戻しても同じ1台のまま調整した値と外部参照を保つ()
        {
            GameObject a = CreateModelA();
            GameObject b = CreateModelB();
            Settings settings = YakimaTankSetupWindow.CreateSettingsAsset(_workspace.Folder + "/New.asset", _workspace.Folder);
            SetModel(settings, a);
            WithWindow(settings, window =>
            {
                YakimaTankBulkPlan bulk = YakimaTankBulkPlan.Create(settings, _workspace.OutputPath);
                Assert.That(YakimaTankBulkPlan.Apply(bulk), Is.Null);
                GenerateAndPlace(window);
            });

            GameObject vehicle = Vehicle();
            Transform container = vehicle.transform.parent;
            var constraint = new GameObject("Outside").AddComponent<LookAtConstraint>();
            constraint.AddSource(new ConstraintSource { sourceTransform = vehicle.transform, weight = 1f });
            string guid = AssetDatabase.AssetPathToGUID(settings.outputPrefabPath);
            Vector3 position = container.position;

            // モデルに依存しない値と素材、画面に出さない装甲（Warning だけ）を手で調整した状態から替える。
            settings.mass = 23456f;
            settings.seatOffset = new Vector3(0.1f, 0.2f, 0.3f);
            settings.fireClip = _workspace.CreateAudioClip("Fire");
            settings.armorZones = new[] { new YakimaTankArmorZone { part = settings.body, value = 12f } };
            EditorUtility.SetDirty(settings);
            object kept = Kept(settings);

            WithWindow(settings, window =>
            {
                SetModel(settings, b);
                string output = TestWorkspace.Hash(settings.outputPrefabPath);
                YakimaTankModelRebind plan = YakimaTankModelRebind.Create(settings);
                Assert.That(NotMatched(plan), Is.EqualTo(new[] { "turrets[0].barrel", "turrets[0].turret" }));
                plan.SelectMatches();
                Assert.That(YakimaTankModelRebind.Apply(plan), Is.Null);

                window.Generate();
                Assert.That(window.Messages.Single(), Does.StartWith("Error 生成"), "未解決の砲塔が残る間は生成しない");
                Draw(window);
                Assert.That(window.CanPlace, Is.False);
                Assert.That(TestWorkspace.Hash(settings.outputPrefabPath), Is.EqualTo(output));
                Assert.That(WheelCount(vehicle), Is.EqualTo(6), "置いた車両は前のモデルのまま");

                PickTurret(settings, b, "Upper/Turret");
                foreach (string side in new[] { "Left", "Right" })
                {
                    string field = side == "Left" ? nameof(Settings.leftWheels) : nameof(Settings.rightWheels);
                    Assert.That(YakimaTankPartFields.Assign(settings, field, b.transform.Find(side + "/Wheel4")), Is.Null);
                }

                Assert.That(Kept(settings), Is.EqualTo(kept));
                GenerateAndPlace(window);
                Assert.That(window.Diagnostics.Select(entry => entry.IsError), Is.EqualTo(new[] { false }), "装甲の Warning だけなら配置まで進める");
            });
            AssertSameVehicle(b, 8);

            WithWindow(settings, window =>
            {
                SetModel(settings, a);
                foreach (string field in new[] { "leftWheels[3]", "rightWheels[3]" })
                {
                    Assert.That(YakimaTankModelRebind.Clear(YakimaTankModelRebind.Create(settings), field), Is.Null, field);
                }

                YakimaTankModelRebind plan = YakimaTankModelRebind.Create(settings);
                Assert.That(NotMatched(plan), Is.EqualTo(new[] { "turrets[0].barrel", "turrets[0].turret" }));
                plan.SelectMatches();
                Assert.That(YakimaTankModelRebind.Apply(plan), Is.Null);
                PickTurret(settings, a, TestWorkspace.TurretPath);
                GenerateAndPlace(window);
            });
            AssertSameVehicle(a, 6);

            void AssertSameVehicle(GameObject model, int wheels)
            {
                Assert.That(Vehicle(), Is.SameAs(vehicle));
                Assert.That(vehicle.transform.parent, Is.SameAs(container));
                Assert.That(container.position, Is.EqualTo(position));
                Assert.That(constraint.GetSource(0).sourceTransform, Is.SameAs(vehicle.transform));
                Assert.That(AssetDatabase.AssetPathToGUID(settings.outputPrefabPath), Is.EqualTo(guid));
                Assert.That(ModelOf(vehicle), Is.SameAs(model));
                Assert.That(WheelCount(vehicle), Is.EqualTo(wheels));
                Assert.That(vehicle.GetComponent<YakimaTankVehicle>().mass, Is.EqualTo(23456f));
                Assert.That(Kept(settings), Is.EqualTo(kept));
                Assert.That(YakimaTankSceneRegistry.Check(_scene), Is.Empty);
            }
        }

        [Test]
        public void Playで試して保存した値は生成し直すまで置いた車両に入らず生成すると置き直さなくても入る()
        {
            Settings settings = _workspace.CreateSettings(CreateModelA());
            WithWindow(settings, GenerateAndPlace);
            GameObject vehicle = Vehicle();
            string id = settings.placementId;
            float before = settings.mass;
            float tried = before + 100f;
            WithWindow(settings, window =>
            {
                // Play の外で描くと作業値を捨てるので、保存が済むまで描かない。
                window.OnPlayModeChanged(PlayModeStateChange.EnteredPlayMode);
                window.WorkingValues.mass = tried;
                window.AskSave();
                Assert.That(window.ConfirmSave(window.SavePlan), Is.True, string.Join("\n", window.Messages));
                window.OnPlayModeChanged(PlayModeStateChange.ExitingPlayMode);
                window.OnPlayModeChanged(PlayModeStateChange.EnteredEditMode);

                Draw(window);
                Assert.That(window.Output.State, Is.EqualTo(State.Outdated));
                Assert.That(window.Output.Changes, Is.EqualTo(new[] { nameof(Settings.mass) }));
                Assert.That(window.CanPlace, Is.False);
                Assert.That(vehicle.GetComponent<YakimaTankVehicle>().mass, Is.EqualTo(before));

                window.Generate();
                Assert.That(window.Messages, Has.Some.StartsWith("車両：生成しました"), string.Join("\n", window.Messages));
                Assert.That(vehicle.GetComponent<YakimaTankVehicle>().mass, Is.EqualTo(tried));
                GenerateAndPlace(window);
            });

            Assert.That(Vehicle(), Is.SameAs(vehicle));
            Assert.That(settings.placementId, Is.EqualTo(id));
        }

        [Test]
        public void READMEに書いた日本語名と変数名の組は画面の名前の表と同じ()
        {
            string text = File.ReadAllText(ReadmePath());
            Dictionary<string, string> labels = YakimaTankFieldLabels.Fields.ToDictionary(field => field.Name, field => field.Label);

            // 固定 1 組の砲塔は、READMEでは番号を付けずに「砲塔」「砲身」「砲口」と書く。
            string[] turret = { "turrets[0].turret", "turrets[0].barrel", "turrets[0].muzzle" };
            foreach (string name in turret)
            {
                labels.Add(name, YakimaTankFieldLabels.Label(name, false).Split('・').Last());
            }

            (string Name, string Before)[] pairs = Regex.Matches(text, @"([^\r\n]*?)」?（`([\w\[\].]+)`）").Cast<Match>()
                .Select(match => (match.Groups[2].Value, match.Groups[1].Value))
                .Where(pair => labels.ContainsKey(pair.Item1)).ToArray();

            Assert.That(pairs.Where(pair => !pair.Before.EndsWith(labels[pair.Name])).Select(pair => $"{pair.Before}（{pair.Name}）"), Is.Empty);
            Assert.That(pairs.Select(pair => pair.Name), Is.SupersetOf(new[]
            {
                nameof(Settings.modelPrefab), nameof(Settings.modelRotation), nameof(Settings.body), nameof(Settings.leftWheels), nameof(Settings.rightWheels),
                nameof(Settings.leftTrackTarget), nameof(Settings.rightTrackTarget), nameof(Settings.leftExtraWheels), nameof(Settings.rightExtraWheels),
                nameof(Settings.outputPrefabPath)
            }.Concat(turret)));
        }

        /// <summary>左右の輪が 3 つずつで、砲塔が車体の下にあり、必須の候補が 1 つに決まるモデル。</summary>
        private GameObject CreateModelA(string name = "ModelA")
        {
            return TestWorkspace.EditModel(_workspace.CreateModel(name), root =>
            {
                foreach (string side in new[] { "Left", "Right" })
                {
                    Transform[] wheels = TestWorkspace.Children(root.Find(side));
                    for (int index = 0; index < wheels.Length; index++)
                    {
                        wheels[index].name = "Wheel" + (index + 1);
                    }
                }
            });
        }

        /// <summary>左右の輪が 4 つずつで、砲塔が車体の外の別の階層にあるモデル。</summary>
        private GameObject CreateModelB()
        {
            return TestWorkspace.EditModel(CreateModelA("ModelB"), root =>
            {
                Transform upper = new GameObject("Upper").transform;
                upper.SetParent(root, false);
                root.Find(TestWorkspace.TurretPath).SetParent(upper, true);
                foreach (string side in new[] { "Left", "Right" })
                {
                    Transform last = root.Find(side + "/Wheel3");
                    Transform added = Object.Instantiate(last, last.parent);
                    added.name = "Wheel4";
                    added.localPosition += Vector3.forward * 0.9f;
                }
            });
        }

        private static void PickTurret(Settings settings, GameObject model, string path)
        {
            YakimaTankModelRebind plan = YakimaTankModelRebind.Create(settings);
            Assert.That(plan.Pick("turrets[0].turret", model.transform.Find(path)), Is.Null);
            Assert.That(plan.Pick("turrets[0].barrel", model.transform.Find(path + "/Barrel")), Is.Null);
            Assert.That(YakimaTankModelRebind.Apply(plan), Is.Null);
            Assert.That(YakimaTankModelRebind.OldFields(settings), Is.Empty);
        }

        private static string[] NotMatched(YakimaTankModelRebind plan)
        {
            return plan.Items.Where(item => item.State != YakimaTankRebindState.Match).Select(item => item.Field).OrderBy(field => field).ToArray();
        }

        /// <summary>差し替えで変わってはいけない値。</summary>
        private static object Kept(Settings settings)
        {
            return (settings.mass, settings.seatOffset, settings.fireClip, settings.armorZones.Single().value,
                settings.outputPrefabPath, settings.placementId, settings.placementPosition);
        }

        private static void GenerateAndPlace(YakimaTankSetupWindow window)
        {
            window.Generate();
            Assert.That(window.Messages, Has.Some.StartsWith("車両：生成しました"), string.Join("\n", window.Messages));
            Draw(window);
            Assert.That(window.Output.State, Is.EqualTo(State.Current));
            Assert.That(window.CanPlace, Is.True);
            window.Place();
            Assert.That(window.Messages.Single(), Does.StartWith("配置："), string.Join("\n", window.Messages));
        }

        private GameObject Vehicle()
        {
            return YakimaTankSceneRegistry.FindVehicles(_scene).Single().gameObject;
        }

        private static int WheelCount(GameObject vehicle)
        {
            return vehicle.GetComponentsInChildren<WheelCollider>(true).Length;
        }

        private static Object ModelOf(GameObject vehicle)
        {
            return PrefabUtility.GetCorrespondingObjectFromOriginalSource(vehicle.transform.Find(YakimaTankSetupService.ModelName).gameObject);
        }

        private static void SetModel(Settings settings, GameObject model)
        {
            var serialized = new SerializedObject(settings);
            serialized.FindProperty(nameof(Settings.modelPrefab)).objectReferenceValue = model;
            serialized.ApplyModifiedProperties();
        }

        /// <summary>パッケージの置き場所は導入の仕方で変わるので、スクリプトの場所から引く。</summary>
        private static string ReadmePath()
        {
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            try
            {
                string script = AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(window));
                return Path.GetDirectoryName(Path.GetDirectoryName(script)) + "/README.md";
            }
            finally
            {
                Object.DestroyImmediate(window);
            }
        }

        private static void Draw(YakimaTankSetupWindow window)
        {
            window.SendEvent(new Event { type = EventType.Layout });
            window.SendEvent(new Event { type = EventType.Repaint });
        }

        private static void WithWindow(Settings settings, Action<YakimaTankSetupWindow> use)
        {
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            try
            {
                var serialized = new SerializedObject(window);
                serialized.FindProperty("settings").objectReferenceValue = settings;
                serialized.FindProperty("step").intValue = (int)YakimaTankSetupStep.Output;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                window.ShowPopup();
                use(window);
            }
            finally
            {
                Object.DestroyImmediate(window);
            }
        }
    }
}
