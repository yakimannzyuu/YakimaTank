using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>
    /// 未知の設定版・旧設定は、検証だけでなく、設定を変えるすべての入口で最初に断る（RF-01）。
    /// 断ったときは、設定アセット・生成物・シーン・履帯クリップのどれも書かない。
    /// </summary>
    public class YakimaTankUnsupportedSettingsTests
    {
        private TestWorkspace _workspace;
        private GameObject _model;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _model = _workspace.CreateModel();
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            yield return TestWorkspace.WaitForDelayCalls();
            TestWorkspace.OpenEmptyScene();
            _workspace.Dispose();
        }

        /// <summary>ファイルの版だけを書き換えた設定（読み込みでは版を変えない）。</summary>
        private YakimaTankSetupSettingsV0_8 Unsupported(int version, string name = "Unsupported")
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model, name + version);
            return TestWorkspace.ReloadAsVersion(settings, version);
        }

        [TestCase(0)]
        [TestCase(7)]
        [TestCase(YakimaTankSetupSettingsV0_8.CurrentSchemaVersion + 1)]
        public void 未知の版の設定には設定の保存で何も書かない(int version)
        {
            YakimaTankSetupSettingsV0_8 settings = Unsupported(version);
            string path = AssetDatabase.GetAssetPath(settings);
            string before = TestWorkspace.Hash(path);
            var request = new SettingsRequest { OutputPrefabPath = _workspace.Folder + "/Other.prefab" };
            request.Values[nameof(YakimaTankSetupSettingsV0_8.mass)] = 4321.0;

            SettingsWriteResult result = YakimaTankSettingsWriter.Write(path, request);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Errors, Has.Some.Contains("設定の版 " + version));
            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(before), "未知の版の設定を書き換えた");
            Assert.That(settings.mass, Is.Not.EqualTo(4321f), "メモリの設定を書き換えた");
            Assert.That(settings.schemaVersion, Is.EqualTo(version));
        }

        [Test]
        public void 旧設定の型には設定の保存で何も書かない()
        {
            var legacy = ScriptableObject.CreateInstance<YakimaTankSetupSettings>();
            legacy.schemaVersion = 7;
            string path = _workspace.Folder + "/Legacy.asset";
            AssetDatabase.CreateAsset(legacy, path);
            AssetDatabase.SaveAssetIfDirty(legacy);
            string before = TestWorkspace.Hash(path);
            var request = new SettingsRequest();
            request.Values[nameof(YakimaTankSetupSettingsV0_8.mass)] = 4321.0;

            SettingsWriteResult result = YakimaTankSettingsWriter.Write(path, request);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Errors, Has.Some.Contains("旧設定"));
            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(before), "旧設定を書き換えた");
        }

        [TestCase(0)]
        [TestCase(YakimaTankSetupSettingsV0_8.CurrentSchemaVersion + 1)]
        public void 未知の版の設定は生成で設定も出力も書かない(int version)
        {
            YakimaTankSetupSettingsV0_8 settings = Unsupported(version);
            string path = AssetDatabase.GetAssetPath(settings);
            string before = TestWorkspace.Hash(path);

            SetupResult direct = YakimaTankSetupService.Generate(settings);

            Assert.That(direct.Succeeded, Is.False);
            Assert.That(direct.Error, Does.Contain("設定の版 " + version));
            Assert.That(AssetDatabase.LoadMainAssetAtPath(settings.outputPrefabPath), Is.Null, "出力を作った");

            // 画面経由は、前段の設定保存より先に断る（未保存の変更も書かない）。
            settings.mass = 4321f;
            EditorUtility.SetDirty(settings);
            SetupResult viaWindow = YakimaTankTrackClipSetup.GenerateVehicle(
                settings, null, null, out var trackMessages, root: _workspace.Folder);

            Assert.That(viaWindow.Succeeded, Is.False);
            Assert.That(viaWindow.Error, Does.Contain("設定の版 " + version));
            Assert.That(trackMessages, Is.Empty);
            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(before), "前段で未知の版の設定を保存した");
            Assert.That(AssetDatabase.LoadMainAssetAtPath(settings.outputPrefabPath), Is.Null, "出力を作った");
        }

        [TestCase(0)]
        [TestCase(YakimaTankSetupSettingsV0_8.CurrentSchemaVersion + 1)]
        public void 未知の版の設定は配置で設定にもシーンにも書かない(int version)
        {
            // シーンを開き直すと読み直した設定のオブジェクトが解放されるので、シーンを先に開く。
            Scene scene = TestWorkspace.OpenEmptyScene();
            YakimaTankSetupSettingsV0_8 settings = Unsupported(version);
            Assert.That(settings != null, Is.True, "設定を読めていない（判定にならない）");
            string path = AssetDatabase.GetAssetPath(settings);
            string before = TestWorkspace.Hash(path);

            PlacementResult single = YakimaTankScenePlacement.Place(settings, scene);

            Assert.That(single.Succeeded, Is.False);
            Assert.That(single.Error, Does.Contain("設定の版 " + version));

            YakimaTankSetupSettingsV0_8 other = _workspace.CreateSettings(_model, "Other");
            PlacementResult field = YakimaTankScenePlacement.PlaceFieldVehicles(settings, other, scene);
            PlacementResult swapped = YakimaTankScenePlacement.PlaceFieldVehicles(other, settings, scene);

            Assert.That(field.Succeeded, Is.False);
            Assert.That(field.Error, Does.Contain("設定の版 " + version));
            Assert.That(swapped.Succeeded, Is.False);
            Assert.That(swapped.Error, Does.Contain("設定の版 " + version));
            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(before), "未知の版の設定に配置を書いた");
            Assert.That(settings.hasPlacement, Is.False);
            Assert.That(settings.placementId, Is.Null.Or.Empty);
            Assert.That(scene.GetRootGameObjects(), Is.Empty, "シーンを変えた");
            Assert.That(scene.isDirty, Is.False);
        }

        [TestCase(0)]
        [TestCase(YakimaTankSetupSettingsV0_8.CurrentSchemaVersion + 1)]
        public void 未知の版の設定にはPlayの作業値を保存しない(int version)
        {
            YakimaTankSetupSettingsV0_8 settings = Unsupported(version);
            string path = AssetDatabase.GetAssetPath(settings);
            string before = TestWorkspace.Hash(path);
            float mass = settings.mass;
            YakimaTankSetupSettingsV0_8 working = Object.Instantiate(settings);
            try
            {
                working.mass = mass + 100f;

                string error = YakimaTankPlayTuning.SaveWorkingValues(working, settings);

                Assert.That(error, Does.Contain("設定の版 " + version));
                Assert.That(settings.mass, Is.EqualTo(mass), "メモリの設定を書き換えた");
                Assert.That(TestWorkspace.Hash(path), Is.EqualTo(before), "未知の版の設定を保存した");
            }
            finally
            {
                Object.DestroyImmediate(working);
            }
        }

        [TestCase(0)]
        [TestCase(YakimaTankSetupSettingsV0_8.CurrentSchemaVersion + 1)]
        public void 未知の版の設定には履帯クリップを適用しない(int version)
        {
            YakimaTankSetupSettingsV0_8 settings = Unsupported(version);
            string path = AssetDatabase.GetAssetPath(settings);
            string before = TestWorkspace.Hash(path);
            AnimationClip clip = _workspace.CreateTrackClip("Assigned", 1f,
                TestWorkspace.TrackShape(TestWorkspace.GeneratedLeftTrackPath, "Shape"));
            settings.leftTrackClip = clip;

            YakimaTankTrackClipSaveResult result = YakimaTankTrackClipAssets.Apply(
                settings, null, new YakimaTankTrackClipApplyRequest { Clear = YakimaTankTrackSides.Left }, _workspace.Folder);
            var messages = YakimaTankTrackClipSetup.Apply(settings, null, null, root: _workspace.Folder);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Diagnostics.Select(d => d.Problem),
                Is.EqualTo(new[] { YakimaTankTrackClipProblem.UnsupportedSettings }));
            Assert.That(messages, Has.Some.Contains("設定の版 " + version));
            Assert.That(settings.leftTrackClip, Is.SameAs(clip), "外す側のクリップを外した");
            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(before), "未知の版の設定を保存した");
        }

        [Test]
        public void 版8の設定は共通の判定を通る()
        {
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(_model);

            Assert.That(YakimaTankSetupValidator.UnsupportedSettingsProblem(settings), Is.Null);
            Assert.That(YakimaTankSetupValidator.UnsupportedSettingsProblem(null), Is.Not.Null);
            Assert.That(YakimaTankSetupValidator.UnsupportedSettingsProblem(_model), Does.Contain("設定アセットではありません"));
        }
    }
}
