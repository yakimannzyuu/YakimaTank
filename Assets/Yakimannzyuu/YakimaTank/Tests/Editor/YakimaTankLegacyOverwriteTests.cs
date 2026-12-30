using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UdonSharp;
using UdonSharpEditor;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using VRC.Udon;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>
    /// 旧出力の明示上書きと退避・復元・再検査の共通化（2C、RF-04・RF-10・RF-11）。
    /// 旧出力は、対応の記録（アセットラベル）を外して再現する。
    /// </summary>
    public class YakimaTankLegacyOverwriteTests
    {
        private TestWorkspace _workspace;
        private GameObject _model;
        private YakimaTankSetupSettingsV0_8 _settings;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _model = _workspace.CreateModel();
            _settings = _workspace.CreateSettings(_model);
            YakimaTankSetupService.BeforeSaveForTests = null;
            YakimaTankSetupService.AfterSaveForTests = null;
            YakimaTankSetupService.BeforeRestoreForTests = null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            YakimaTankSetupService.BeforeSaveForTests = null;
            YakimaTankSetupService.AfterSaveForTests = null;
            YakimaTankSetupService.BeforeRestoreForTests = null;
            yield return TestWorkspace.WaitForDelayCalls();
            _workspace.Dispose();
        }

        private void GenerateOrFail(YakimaTankSetupSettingsV0_8 settings = null)
        {
            SetupResult result = YakimaTankSetupService.Generate(settings ?? _settings);
            Assert.That(result.Succeeded, Is.True, result.Error);
        }

        /// <summary>生成済みの出力を、対応未記録の旧出力の状態に戻す。</summary>
        private void MakeLegacy()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            AssetDatabase.SetLabels(prefab, new string[0]);
        }

        private void AddUnmanagedChild()
        {
            GameObject contents = PrefabUtility.LoadPrefabContents(_settings.outputPrefabPath);
            var marker = new GameObject("UserMarker");
            marker.transform.SetParent(contents.transform, false);
            var inner = new GameObject("Inner");
            inner.transform.SetParent(marker.transform, false);
            PrefabUtility.SaveAsPrefabAsset(contents, _settings.outputPrefabPath);
            PrefabUtility.UnloadPrefabContents(contents);
        }

        [Test]
        public void 旧出力は通常生成で上書きせず明示上書きでGUIDと管理外の子を保ち次回は通常更新になる()
        {
            GenerateOrFail();
            AddUnmanagedChild();
            MakeLegacy();
            string guid = AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath);
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);
            _settings.mass = 1234f;

            YakimaTankGenerationPlan plan = YakimaTankSetupService.Plan(_settings);
            Assert.That(plan.Ownership, Is.EqualTo(YakimaTankGenerationOwnership.UnadoptedGenerated));
            Assert.That(plan.RequiresExplicitOverwrite, Is.True);
            Assert.That(plan.CanWrite, Is.False, "通常生成で書ける計画になっている");
            Assert.That(plan.CanWriteWithExplicitOverwrite, Is.True, plan.Describe());
            Assert.That(plan.UnconfirmedScopes, Is.Not.Empty, "未確認の範囲が計画に出ていない");

            SetupResult refused = YakimaTankSetupService.Generate(_settings);
            Assert.That(refused.Succeeded, Is.False);
            Assert.That(refused.RequiresExplicitOverwrite, Is.True);
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before),
                "明示確認なしで旧出力が変わった");

            YakimaTankOverwriteConfirmation confirmation =
                YakimaTankSetupService.CreateOverwriteConfirmation(_settings);
            Assert.That(confirmation, Is.Not.Null);
            Assert.That(confirmation.OutputPath, Is.EqualTo(_settings.outputPrefabPath));
            Assert.That(confirmation.Summary, Does.Contain(_settings.outputPrefabPath));

            SetupResult overwritten = YakimaTankSetupService.Generate(_settings, confirmation);
            Assert.That(overwritten.Succeeded, Is.True, overwritten.Error);
            Assert.That(AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath), Is.EqualTo(guid),
                "明示上書きで GUID が変わった");
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            Assert.That(prefab.transform.Find("UserMarker/Inner"), Is.Not.Null,
                "管理外の子が消えた");

            // 成功後は対応が記録され、同一設定の再生成は確認なしの通常更新になる。
            YakimaTankGenerationPlan after = YakimaTankSetupService.Plan(_settings);
            Assert.That(after.Ownership, Is.EqualTo(YakimaTankGenerationOwnership.Generated));
            Assert.That(after.CanWrite, Is.True, after.Describe());
            GenerateOrFail();
        }

        [Test]
        public void 未割り当て参照を持つ設定でも明示上書きの確認を作成できる()
        {
            GenerateOrFail();
            MakeLegacy();

            // 未割り当て・破棄済みの Unity 参照は object 型の null 比較を通るため、
            // 指紋計算が名前を読もうとして例外にならないことを固定する。
            var burst = new GameObject("DestroyedBurst");
            _settings.destroyedBurstPrefab = burst;
            Object.DestroyImmediate(burst);
            Assert.That(_settings.destroyedBurstPrefab == null, Is.True);

            YakimaTankOverwriteConfirmation confirmation = null;
            Assert.DoesNotThrow(() =>
                confirmation = YakimaTankSetupService.CreateOverwriteConfirmation(_settings));
            Assert.That(confirmation, Is.Not.Null);
            Assert.That(confirmation.OutputPath, Is.EqualTo(_settings.outputPrefabPath));
            Assert.That(confirmation.Summary, Does.Contain(_settings.outputPrefabPath));

            SetupResult overwritten = YakimaTankSetupService.Generate(_settings, confirmation);
            Assert.That(overwritten.Succeeded, Is.True, overwritten.Error);
        }

        [Test]
        public void 旧形式の同期値を持つ既存Prefabを更新すると同期の初期値に戻る()
        {
            GenerateOrFail();

            // 旧形式で生成した Prefab その場更新の再現。proxy が保持した旧い同期値が
            // 接続工程で裏の Udon へ写し戻され、保存後検査で落ちていた（形式3切替時）。
            GameObject contents = PrefabUtility.LoadPrefabContents(_settings.outputPrefabPath);
            YakimaTankVehicleSync sync = Proxy<YakimaTankVehicleSync>(contents);
            sync.syncFormat = 1;
            sync.syncEpoch = 7;
            sync.syncPosition = new Vector3(1f, 2f, 3f);
            sync.syncRotation = Quaternion.Euler(0f, 90f, 0f);
            sync.syncVelocity = Vector3.one;
            sync.syncAngularVelocity = Vector3.one;
            sync.syncStopped = true;
            sync.syncDriver = 3;
            sync.syncSender = 3;
            sync.syncResetApplied = 5;
            sync.syncThrottle = 0.5f;
            sync.syncSteer = -0.5f;
            sync.syncBrake = 1f;
            sync.syncEngineRpm = 2000f;
            YakimaTankWeaponSync weapon = Proxy<YakimaTankWeaponSync>(contents);
            weapon.syncFormat = 1;
            weapon.syncYaw = 30f;
            weapon.syncPitch = -10f;
            weapon.syncLoaded = false;
            weapon.syncFireNumber = 9;
            weapon.syncFirePosition = Vector3.one;
            weapon.syncFireDirection = Vector3.forward;
            weapon.syncResetApplied = 5;
            YakimaTankLife life = Proxy<YakimaTankLife>(contents);
            life.syncFormat = 1;
            life.syncHealth = 10;
            life.syncRespawnGeneration = 2;
            life.syncHitPlayers = new[] { 3 };
            life.syncHitNumbers = new[] { 4 };
            life.syncResetApplied = 5;
            foreach (UdonSharpBehaviour proxy in new UdonSharpBehaviour[] { sync, weapon, life })
            {
                UdonSharpEditorUtility.CopyProxyToUdon(proxy);
            }

            PrefabUtility.SaveAsPrefabAsset(contents, _settings.outputPrefabPath);
            PrefabUtility.UnloadPrefabContents(contents);
            MakeLegacy();
            string guid = AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath);

            YakimaTankOverwriteConfirmation confirmation =
                YakimaTankSetupService.CreateOverwriteConfirmation(_settings);
            Assert.That(confirmation, Is.Not.Null);
            SetupResult overwritten = YakimaTankSetupService.Generate(_settings, confirmation);
            Assert.That(overwritten.Succeeded, Is.True, overwritten.Error);
            Assert.That(AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath), Is.EqualTo(guid));

            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            UdonBehaviour savedSync = SavedUdon<YakimaTankVehicleSync>(prefab);
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncFormat), YakimaTankVehicleSync.SyncFormat),
                Is.EqualTo(YakimaTankVehicleSync.SyncFormat));
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncEpoch), 0), Is.EqualTo(0));
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncPosition), Vector3.zero), Is.EqualTo(Vector3.zero));
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncRotation), Quaternion.identity), Is.EqualTo(Quaternion.identity));
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncVelocity), Vector3.zero), Is.EqualTo(Vector3.zero));
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncAngularVelocity), Vector3.zero), Is.EqualTo(Vector3.zero));
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncStopped), false), Is.False);
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncDriver), YakimaTankVehicleSync.NoPlayer),
                Is.EqualTo(YakimaTankVehicleSync.NoPlayer));
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncSender), YakimaTankVehicleSync.NoPlayer),
                Is.EqualTo(YakimaTankVehicleSync.NoPlayer));
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncResetApplied), YakimaTankResetController.Unknown),
                Is.EqualTo(YakimaTankResetController.Unknown));
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncThrottle), 0f), Is.EqualTo(0f));
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncSteer), 0f), Is.EqualTo(0f));
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncBrake), 0f), Is.EqualTo(0f));
            Assert.That(SavedOr(savedSync, nameof(YakimaTankVehicleSync.syncEngineRpm), 0f), Is.EqualTo(0f));

            UdonBehaviour savedWeapon = SavedUdon<YakimaTankWeaponSync>(prefab);
            Assert.That(SavedOr(savedWeapon, nameof(YakimaTankWeaponSync.syncFormat), YakimaTankWeaponSync.SyncFormat),
                Is.EqualTo(YakimaTankWeaponSync.SyncFormat));
            Assert.That(SavedOr(savedWeapon, nameof(YakimaTankWeaponSync.syncYaw), 0f), Is.EqualTo(0f));
            Assert.That(SavedOr(savedWeapon, nameof(YakimaTankWeaponSync.syncPitch), 0f), Is.EqualTo(0f));
            Assert.That(SavedOr(savedWeapon, nameof(YakimaTankWeaponSync.syncLoaded), true), Is.True);
            Assert.That(SavedOr(savedWeapon, nameof(YakimaTankWeaponSync.syncFireNumber), 0), Is.EqualTo(0));
            Assert.That(SavedOr(savedWeapon, nameof(YakimaTankWeaponSync.syncFirePosition), Vector3.zero), Is.EqualTo(Vector3.zero));
            Assert.That(SavedOr(savedWeapon, nameof(YakimaTankWeaponSync.syncFireDirection), Vector3.zero), Is.EqualTo(Vector3.zero));
            Assert.That(SavedOr(savedWeapon, nameof(YakimaTankWeaponSync.syncResetApplied), YakimaTankResetController.Unknown),
                Is.EqualTo(YakimaTankResetController.Unknown));

            UdonBehaviour savedLife = SavedUdon<YakimaTankLife>(prefab);
            Assert.That(SavedOr(savedLife, nameof(YakimaTankLife.syncFormat), YakimaTankLife.SyncFormat),
                Is.EqualTo(YakimaTankLife.SyncFormat));
            Assert.That(SavedOr(savedLife, nameof(YakimaTankLife.syncHealth), -1), Is.EqualTo(-1));
            Assert.That(SavedOr(savedLife, nameof(YakimaTankLife.syncRespawnGeneration), 0), Is.EqualTo(0));
            Assert.That(SavedOr(savedLife, nameof(YakimaTankLife.syncHitPlayers), new int[0]), Is.Empty);
            Assert.That(SavedOr(savedLife, nameof(YakimaTankLife.syncHitNumbers), new int[0]), Is.Empty);
            Assert.That(SavedOr(savedLife, nameof(YakimaTankLife.syncResetApplied), YakimaTankResetController.Unknown),
                Is.EqualTo(YakimaTankResetController.Unknown));
        }

        private static UdonBehaviour SavedUdon<T>(GameObject root)
        {
            return root.GetComponentsInChildren<UdonBehaviour>(true)
                .Single(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(T));
        }

        private static T Proxy<T>(GameObject root) where T : UdonSharpBehaviour
        {
            return (T)UdonSharpEditorUtility.GetProxyBehaviour(SavedUdon<T>(root));
        }

        // UdonSharp は宣言の初期値と同じ値を裏の Udon に書かないことがある。
        private static T SavedOr<T>(UdonBehaviour behaviour, string name, T initial)
        {
            return behaviour.publicVariables.TryGetVariableValue(name, out T value) ? value : initial;
        }

        [Test]
        public void 確認後に設定が変わったら明示上書きでも書き込まない()
        {
            GenerateOrFail();
            MakeLegacy();
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);
            YakimaTankOverwriteConfirmation confirmation =
                YakimaTankSetupService.CreateOverwriteConfirmation(_settings);
            Assert.That(confirmation, Is.Not.Null);

            _settings.mass = 999f;
            SetupResult result = YakimaTankSetupService.Generate(_settings, confirmation);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error, Does.Contain("再確認"));
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before),
                "確認後の変更で旧出力が変わった");
        }

        /// <summary>確認の後に change をしてから確認を渡すと、何も書かずに止まることを確かめる（RF-10）。</summary>
        private void AssertStopsAfterConfirmation(Action change, string because)
        {
            GenerateOrFail();
            MakeLegacy();
            string output = _settings.outputPrefabPath;
            string controllerPath = YakimaTankTrackDisplay.ControllerPath(output);
            string before = TestWorkspace.Hash(output);
            string controllerBefore = TestWorkspace.Hash(controllerPath);
            YakimaTankOverwriteConfirmation confirmation =
                YakimaTankSetupService.CreateOverwriteConfirmation(_settings);
            Assert.That(confirmation, Is.Not.Null);
            // 変更しなければ通ること（判定になること）は、ほかの試験の明示上書きの成功で確かめている。
            Assert.That(YakimaTankSetupService.OverwriteStopError(
                _settings, YakimaTankSetupService.Plan(_settings), confirmation), Is.Null, "変更前から止まる（判定にならない）");

            change();
            SetupResult result = YakimaTankSetupService.Generate(_settings, confirmation);

            Assert.That(result.Succeeded, Is.False, because + "を見逃して書き込んだ");
            Assert.That(result.Error, Does.Contain("再確認"), because);
            Assert.That(TestWorkspace.Hash(output), Is.EqualTo(before), because + "で旧出力が変わった");
            Assert.That(TestWorkspace.Hash(controllerPath), Is.EqualTo(controllerBefore), because + "で Controller が変わった");
        }

        [Test]
        public void 確認後に同じ名前の別のTransformへ差し替えたら明示上書きでも書き込まない()
        {
            // 左の転輪はどれも「Wheel」という名前。パスと名前だけでは並びの入れ替えを区別できない。
            AssertStopsAfterConfirmation(
                () => _settings.leftWheels = _settings.leftWheels.Reverse().ToArray(),
                "同じ名前の転輪の入れ替え");
        }

        [Test]
        public void 確認後に表示で丸まる小さな数値を変えたら明示上書きでも書き込まない()
        {
            AssertStopsAfterConfirmation(
                () => _settings.seatOffset = _settings.seatOffset + new Vector3(0.001f, 0f, 0f),
                "座席のずらしの小さな変更");
        }

        [Test]
        public void 確認後に浮動小数の最小の差を変えたら明示上書きでも書き込まない()
        {
            AssertStopsAfterConfirmation(
                () => _settings.mass = BitConverter.ToSingle(
                    BitConverter.GetBytes(BitConverter.ToInt32(BitConverter.GetBytes(_settings.mass), 0) + 1), 0),
                "質量の最小の差");
        }

        [TestCase(nameof(YakimaTankSetupSettingsV0_8.leftTrackCycleMeters))]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.rightTrackCycleMeters))]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.leftTrackClip))]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.rightTrackClip))]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget))]
        [TestCase(nameof(YakimaTankSetupSettingsV0_8.rightTrackTarget))]
        public void 確認後に履帯の項目を変えたら明示上書きでも書き込まない(string field)
        {
            // 履帯の対象は同じモデルの中から選ぶ。別のモデルの部位だと、確認の照合より前に旧参照の Error で止まる。
            _model = _workspace.CreateModel("TrackSource", withEffectParts: true);
            _settings = _workspace.CreateSettings(_model, "TrackSettings");
            AssertStopsAfterConfirmation(() =>
            {
                switch (field)
                {
                    case nameof(YakimaTankSetupSettingsV0_8.leftTrackCycleMeters):
                        _settings.leftTrackCycleMeters += 0.5f;
                        break;
                    case nameof(YakimaTankSetupSettingsV0_8.rightTrackCycleMeters):
                        _settings.rightTrackCycleMeters += 0.5f;
                        break;
                    case nameof(YakimaTankSetupSettingsV0_8.leftTrackClip):
                        _settings.leftTrackClip = _workspace.CreateTrackClip("LeftAfter", 1f,
                            TestWorkspace.TrackShape(TestWorkspace.GeneratedLeftTrackPath, "Shape"));
                        break;
                    case nameof(YakimaTankSetupSettingsV0_8.rightTrackClip):
                        _settings.rightTrackClip = _workspace.CreateTrackClip("RightAfter", 1f,
                            TestWorkspace.TrackShape(TestWorkspace.GeneratedRightTrackPath, "Shape"));
                        break;
                    case nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget):
                        _settings.leftTrackTarget = TrackRenderer(TestWorkspace.LeftTrackPath);
                        break;
                    case nameof(YakimaTankSetupSettingsV0_8.rightTrackTarget):
                        _settings.rightTrackTarget = TrackRenderer(TestWorkspace.RightTrackPath);
                        break;
                }
            }, field + " の変更");
        }

        /// <summary>履帯の対象にする SkinnedMeshRenderer（今のモデルの中）。</summary>
        private SkinnedMeshRenderer TrackRenderer(string path)
        {
            return _model.transform.Find(path).GetComponent<SkinnedMeshRenderer>();
        }

        [Test]
        public void 確認後に旧出力を参照する配置が増えたら明示上書きでも書き込まない()
        {
            Scene scene = TestWorkspace.OpenEmptyScene();
            try
            {
                AssertStopsAfterConfirmation(() =>
                {
                    GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
                    PrefabUtility.InstantiatePrefab(prefab, scene);
                }, "確認画面に出していない配置");
            }
            finally
            {
                TestWorkspace.OpenEmptyScene();
            }
        }

        [Test]
        public void 確認後に通常更新できる出力へ切り替えたら確認を渡しても書き込まない()
        {
            string otherPath = _workspace.Folder + "/Generated/Other.prefab";
            AssertStopsAfterConfirmation(
                () => _settings.outputPrefabPath = otherPath,
                "出力先の切り替え");
            Assert.That(AssetDatabase.LoadMainAssetAtPath(otherPath), Is.Null, "切り替えた先に書き込んだ");
        }

        [Test]
        public void 手で編集した表示用のControllerは通常生成でも旧出力の明示上書きでも書き換えない()
        {
            GenerateOrFail();
            string controllerPath = YakimaTankTrackDisplay.ControllerPath(_settings.outputPrefabPath);
            var controller = AssetDatabase.LoadAssetAtPath<UnityEditor.Animations.AnimatorController>(controllerPath);
            controller.AddParameter("HandAdded", AnimatorControllerParameterType.Float);
            controller.AddLayer("HandLayer");
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
            string controllerBefore = TestWorkspace.Hash(controllerPath);
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);

            YakimaTankGenerationPlan plan = YakimaTankSetupService.Plan(_settings);
            Assert.That(plan.Conflicts.Select(conflict => conflict.Path), Has.Member(controllerPath), plan.Describe());
            SetupResult normal = YakimaTankSetupService.Generate(_settings);
            Assert.That(normal.Succeeded, Is.False, "手で編集した Controller を通常生成で書き換えた");
            Assert.That(normal.Diagnostics.Any(d => d.Severity == SetupSeverity.Error && d.Message.Contains("手で編集")), Is.True);

            MakeLegacy();
            Assert.That(YakimaTankSetupService.CreateOverwriteConfirmation(_settings), Is.Null,
                "手で編集した Controller を明示上書きの対象にした");
            SetupResult overwrite = YakimaTankSetupService.Generate(_settings);
            Assert.That(overwrite.Succeeded, Is.False);

            controller = AssetDatabase.LoadAssetAtPath<UnityEditor.Animations.AnimatorController>(controllerPath);
            Assert.That(TestWorkspace.Hash(controllerPath), Is.EqualTo(controllerBefore), "Controller が変わった");
            Assert.That(controller.parameters.Select(p => p.name), Has.Member("HandAdded"), "手で足したパラメーターが消えた");
            Assert.That(controller.layers.Select(l => l.name), Has.Member("HandLayer"), "手で足したレイヤーが消えた");
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before));
        }

        [Test]
        public void 状態に手で遷移を足した表示用のControllerは書き換えない()
        {
            GenerateOrFail();
            string controllerPath = YakimaTankTrackDisplay.ControllerPath(_settings.outputPrefabPath);
            var controller = AssetDatabase.LoadAssetAtPath<UnityEditor.Animations.AnimatorController>(controllerPath);
            UnityEditor.Animations.AnimatorState state = YakimaTankTrackDisplay.State(controller, YakimaTankTrackDisplay.LeftLayer);
            state.AddExitTransition();
            EditorUtility.SetDirty(state);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
            string controllerBefore = TestWorkspace.Hash(controllerPath);

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False, "手で足した遷移を消して書き換えた");
            Assert.That(TestWorkspace.Hash(controllerPath), Is.EqualTo(controllerBefore));
            Assert.That(YakimaTankTrackDisplay.UnmanagedEdit(
                AssetDatabase.LoadAssetAtPath<UnityEditor.Animations.AnimatorController>(controllerPath)), Is.Not.Null);
        }

        [TestCase("右のレイヤーのウェイト")]
        [TestCase("レイヤーのブレンド")]
        [TestCase("レイヤーのIK")]
        [TestCase("レイヤーのマスク")]
        [TestCase("状態の速度")]
        [TestCase("状態のWriteDefaults")]
        [TestCase("状態のタグ")]
        [TestCase("状態のミラー")]
        [TestCase("状態のサイクルオフセット")]
        [TestCase("ブレンドツリー")]
        [TestCase("余分なサブアセット")]
        public void 生成の形から外れた表示用のControllerは管理外の編集として書き換えない(string edit)
        {
            GenerateOrFail();
            string controllerPath = YakimaTankTrackDisplay.ControllerPath(_settings.outputPrefabPath);
            var controller = AssetDatabase.LoadAssetAtPath<UnityEditor.Animations.AnimatorController>(controllerPath);
            Assert.That(YakimaTankTrackDisplay.UnmanagedEdit(controller), Is.Null, "生成したままで管理外の編集とみなした（判定にならない）");
            UnityEditor.Animations.AnimatorControllerLayer[] layers = controller.layers;
            UnityEditor.Animations.AnimatorState state = YakimaTankTrackDisplay.State(controller, YakimaTankTrackDisplay.RightLayer);
            switch (edit)
            {
                case "右のレイヤーのウェイト":
                    layers[YakimaTankTrackDisplay.RightLayer].defaultWeight = 0.5f;
                    break;
                case "レイヤーのブレンド":
                    layers[YakimaTankTrackDisplay.RightLayer].blendingMode = UnityEditor.Animations.AnimatorLayerBlendingMode.Additive;
                    break;
                case "レイヤーのIK":
                    layers[YakimaTankTrackDisplay.LeftLayer].iKPass = true;
                    break;
                case "レイヤーのマスク":
                    var mask = new AvatarMask { name = "HandMask" };
                    AssetDatabase.AddObjectToAsset(mask, controller);
                    layers[YakimaTankTrackDisplay.RightLayer].avatarMask = mask;
                    break;
                case "状態の速度":
                    state.speed = 1f;
                    break;
                case "状態のWriteDefaults":
                    state.writeDefaultValues = true;
                    break;
                case "状態のタグ":
                    state.tag = "Hand";
                    break;
                case "状態のミラー":
                    state.mirror = true;
                    break;
                case "状態のサイクルオフセット":
                    state.cycleOffset = 0.5f;
                    break;
                case "ブレンドツリー":
                    var tree = new UnityEditor.Animations.BlendTree { name = "HandTree" };
                    AssetDatabase.AddObjectToAsset(tree, controller);
                    state.motion = tree;
                    break;
                case "余分なサブアセット":
                    AssetDatabase.AddObjectToAsset(new AnimationClip { name = "Stray" }, controller);
                    break;
            }

            controller.layers = layers;
            EditorUtility.SetDirty(state);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
            string controllerBefore = TestWorkspace.Hash(controllerPath);

            Assert.That(YakimaTankTrackDisplay.UnmanagedEdit(controller), Is.Not.Null, edit + "を管理外の編集とみなさない");
            SetupResult result = YakimaTankSetupService.Generate(_settings);
            Assert.That(result.Succeeded, Is.False, edit + "を書き換えた");
            Assert.That(TestWorkspace.Hash(controllerPath), Is.EqualTo(controllerBefore), edit + "で Controller が変わった");
        }

        [Test]
        public void 前段が左だけを書く照合では右の履帯の項目の変更で止まり左の項目の変更は通す()
        {
            GenerateOrFail();
            MakeLegacy();
            YakimaTankOverwriteConfirmation confirmation =
                YakimaTankSetupService.CreateOverwriteConfirmation(_settings);
            Assert.That(confirmation, Is.Not.Null);
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);

            float right = _settings.rightTrackCycleMeters;
            _settings.rightTrackCycleMeters = right + 0.5f;
            SetupResult stopped = YakimaTankSetupService.Generate(_settings, confirmation, YakimaTankTrackSides.Left);
            Assert.That(stopped.Succeeded, Is.False, "前段が書かない右の変更を見逃した");
            Assert.That(stopped.Error, Does.Contain("再確認"));
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before));

            _settings.rightTrackCycleMeters = right;
            _settings.leftTrackCycleMeters += 0.5f;
            SetupResult allowed = YakimaTankSetupService.Generate(_settings, confirmation, YakimaTankTrackSides.Left);
            Assert.That(allowed.Succeeded, Is.True, "前段が書く左の変更で止めた: " + allowed.Error);
        }

        [Test]
        public void 生成したままの表示用のControllerは管理外の編集とみなさない()
        {
            GenerateOrFail();
            string controllerPath = YakimaTankTrackDisplay.ControllerPath(_settings.outputPrefabPath);
            Assert.That(YakimaTankTrackDisplay.UnmanagedEdit(
                AssetDatabase.LoadAssetAtPath<UnityEditor.Animations.AnimatorController>(controllerPath)), Is.Null);
            GenerateOrFail();
        }

        [Test]
        public void 復元に失敗した後の再試行でも最初の退避は上書きされず残る()
        {
            GenerateOrFail();
            string original = TestWorkspace.Hash(_settings.outputPrefabPath);
            var created = new System.Collections.Generic.List<string>();
            try
            {
                YakimaTankSetupService.AfterSaveForTests =
                    _ => throw new InvalidOperationException("テストの失敗");
                YakimaTankSetupService.BeforeRestoreForTests = targetPath =>
                {
                    if (targetPath == _settings.outputPrefabPath)
                    {
                        throw new InvalidOperationException("復元のテストの失敗");
                    }
                };

                _settings.mass = 1f;
                string firstBackup = BackupOf(YakimaTankSetupService.Generate(_settings), created);
                Assert.That(TestWorkspace.Hash(firstBackup), Is.EqualTo(original), "最初の退避が元の中身でない（判定にならない）");
                Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.Not.EqualTo(original),
                    "復元に失敗した状態になっていない（判定にならない）");

                // 復元に失敗した後の再試行。今の（壊れた）中身が、最初の退避を上書きしてはいけない。
                _settings.mass = 2f;
                string secondBackup = BackupOf(YakimaTankSetupService.Generate(_settings), created);
                Assert.That(secondBackup, Is.Not.EqualTo(firstBackup), "再試行が同じ退避先を使った");
                Assert.That(TestWorkspace.Hash(firstBackup), Is.EqualTo(original), "再試行で最初の退避が上書きされた");

                // 成功しても、復元に失敗した要求の退避は消さない。成功した要求の退避は残さない。
                YakimaTankSetupService.AfterSaveForTests = null;
                YakimaTankSetupService.BeforeRestoreForTests = null;
                string[] before = BackupDirectories();
                GenerateOrFail();
                Assert.That(File.Exists(firstBackup), Is.True, "復元に失敗した要求の退避が消えた");
                Assert.That(File.Exists(secondBackup), Is.True);
                Assert.That(BackupDirectories(), Is.EquivalentTo(before), "成功した要求の退避が残った");
            }
            finally
            {
                foreach (string directory in created)
                {
                    if (Directory.Exists(directory))
                    {
                        Directory.Delete(directory, true);
                    }
                }
            }
        }

        private static string[] BackupDirectories()
        {
            return Directory.Exists(YakimaTankGenerationTransaction.BackupRoot)
                ? Directory.GetDirectories(YakimaTankGenerationTransaction.BackupRoot)
                : new string[0];
        }

        /// <summary>復元失敗の報告から出力 Prefab の退避先を取り出す。</summary>
        private string BackupOf(SetupResult result, System.Collections.Generic.List<string> created)
        {
            Assert.That(result.Succeeded, Is.False);
            string error = result.RestoreErrors.SingleOrDefault(e => e.StartsWith(_settings.outputPrefabPath));
            Assert.That(error, Is.Not.Null, "復元失敗に出力 Prefab が出ていない: " + string.Join("; ", result.RestoreErrors));
            Match match = Regex.Match(error, "退避先: ([^）]+)）");
            Assert.That(match.Success, Is.True, error);
            string backup = match.Groups[1].Value;
            created.Add(Path.GetDirectoryName(backup));
            Assert.That(File.Exists(backup), Is.True, "報告した退避先がない: " + backup);
            return backup;
        }

        [Test]
        public void 別設定の生成物も明示上書きが要り元のモデルと別物は対象外()
        {
            GenerateOrFail();
            YakimaTankSetupSettingsV0_8 other = _workspace.CreateSettings(_model, "OtherSettings");
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);

            SetupResult refused = YakimaTankSetupService.Generate(other);
            Assert.That(refused.Succeeded, Is.False, "別設定が確認なしで上書きした");
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before));

            // 元のモデルを出力先にしても、明示上書きの対象にはならない。
            other.outputPrefabPath = AssetDatabase.GetAssetPath(_model);
            Assert.That(YakimaTankSetupService.CreateOverwriteConfirmation(other), Is.Null);
            SetupResult modelResult = YakimaTankSetupService.Generate(other);
            Assert.That(modelResult.Succeeded, Is.False);
        }

        [UnityTest]
        public IEnumerator 持ち主を確かめられない物が混じる出力先はリセットで何も消さない([Values(
            "旧出力", "別設定の生成物", "手で編集したController", "設定アセットがない", "素材として使用中", "大文字違いの素材", "別物のPrefab", "読めないファイル")] string kind)
        {
            GenerateOrFail();
            yield return TestWorkspace.WaitForDelayCalls();
            string output = _settings.outputPrefabPath;
            string controllerPath = YakimaTankTrackDisplay.ControllerPath(output);
            string record = YakimaTankOutputRecord.PathFor(YakimaTankGenerationPlan.SettingsGuid(_settings));
            YakimaTankSetupSettingsV0_8 target = _settings;
            string typed = output;
            string reason = null;
            switch (kind)
            {
                case "旧出力":
                    MakeLegacy();
                    File.Delete(record);
                    reason = "確かめられません";
                    break;
                case "別設定の生成物":
                    target = _workspace.CreateSettings(_model, "OtherSettings");
                    reason = "ほかの設定";
                    break;
                case "手で編集したController":
                    var controller = AssetDatabase.LoadAssetAtPath<UnityEditor.Animations.AnimatorController>(controllerPath);
                    controller.AddParameter("HandAdded", AnimatorControllerParameterType.Float);
                    AssetDatabase.SaveAssetIfDirty(controller);
                    reason = "手で編集";
                    break;
                case "設定アセットがない":
                    target = _workspace.CreateSettings(_model, "OtherSettings");
                    AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(_settings));
                    reason = "もうありません";
                    break;
                case "素材として使用中":
                case "大文字違いの素材":
                    // 保存していない割り当ても見る。
                    _workspace.CreateSettings(_model, "OtherSettings").impactEffectPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(output);
                    typed = kind == "大文字違いの素材" ? output.Replace("Vehicle.prefab", "VEHICLE.prefab") : output;
                    reason = "素材として使って";
                    break;
                case "別物のPrefab":
                    AssetDatabase.DeleteAsset(output);
                    var plain = new GameObject("Plain");
                    PrefabUtility.SaveAsPrefabAsset(plain, output);
                    Object.DestroyImmediate(plain);
                    AssetDatabase.SetLabels(AssetDatabase.LoadMainAssetAtPath(output),
                        new[] { YakimaTankGenerationPlan.AdoptionLabelPrefix + YakimaTankGenerationPlan.SettingsGuid(_settings) });
                    reason = "このツールで作った車両ではありません";
                    break;
                case "読めないファイル":
                    AssetDatabase.DeleteAsset(output);
                    File.WriteAllText(output, "not a prefab");
                    reason = "読めないファイル";
                    break;
            }

            string[] before = { TestWorkspace.Hash(output), TestWorkspace.Hash(controllerPath) };
            YakimaTankOutputOccupancy.TrashForTests = AssetDatabase.DeleteAsset;
            try
            {
                YakimaTankOutputOccupancy shown = YakimaTankOutputOccupancy.Evaluate(target, typed);
                YakimaTankOutputResetResult result = YakimaTankOutputOccupancy.Reset(shown);

                Assert.That(shown.CanReset, Is.False, shown.Describe());
                Assert.That(shown.Files.Any(file => file.KeepReason != null && file.KeepReason.Contains(reason)), Is.True, "残す理由が違う: " + shown.Describe());
                Assert.That(result.Succeeded, Is.False);
                Assert.That(result.Removed, Is.Empty);
                Assert.That(new[] { TestWorkspace.Hash(output), TestWorkspace.Hash(controllerPath) }, Is.EqualTo(before));
            }
            finally
            {
                YakimaTankOutputOccupancy.TrashForTests = null;
                if (File.Exists(record))
                {
                    File.Delete(record);
                }
            }
        }

        [Test]
        public void 画面経由でも確認がなければ前段も含めて書き込まない()
        {
            GenerateOrFail();
            MakeLegacy();
            string settingsPath = AssetDatabase.GetAssetPath(_settings);
            string settingsBefore = TestWorkspace.Hash(settingsPath);
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);
            _settings.mass = 4321f;
            EditorUtility.SetDirty(_settings);

            SetupResult result = YakimaTankTrackClipSetup.GenerateVehicle(
                _settings, null, null, out _, root: _workspace.Folder);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.RequiresExplicitOverwrite, Is.True);
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before));
            Assert.That(TestWorkspace.Hash(settingsPath), Is.EqualTo(settingsBefore),
                "確認なしで前段の設定保存が走った");
        }

        [Test]
        public void 画面経由でも確認後に設定が変わったら前段も含めて書き込まない()
        {
            GenerateOrFail();
            MakeLegacy();
            string settingsPath = AssetDatabase.GetAssetPath(_settings);
            string settingsBefore = TestWorkspace.Hash(settingsPath);
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);
            YakimaTankOverwriteConfirmation confirmation =
                YakimaTankSetupService.CreateOverwriteConfirmation(_settings);
            Assert.That(confirmation, Is.Not.Null);
            _settings.mass = 4321f;
            EditorUtility.SetDirty(_settings);

            SetupResult result = YakimaTankTrackClipSetup.GenerateVehicle(
                _settings, null, null, confirmation, out _, root: _workspace.Folder);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error, Does.Contain("再確認"));
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before));
            Assert.That(TestWorkspace.Hash(settingsPath), Is.EqualTo(settingsBefore),
                "確認後の変更で前段の設定保存が走った");
        }

        [Test]
        public void 明示上書きの保存後失敗では旧Prefabとメタ情報を復元し対応は未確定のまま()
        {
            GenerateOrFail();
            AddUnmanagedChild();
            MakeLegacy();
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);
            string metaBefore = TestWorkspace.Hash(_settings.outputPrefabPath + ".meta");
            string guid = AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath);
            YakimaTankOverwriteConfirmation confirmation =
                YakimaTankSetupService.CreateOverwriteConfirmation(_settings);
            YakimaTankSetupService.AfterSaveForTests =
                _ => throw new InvalidOperationException("テストの失敗");
            _settings.mass = 1f;
            // 確認の指紋は設定の値を含むので、失敗させる生成用に確認を取り直す。
            confirmation = YakimaTankSetupService.CreateOverwriteConfirmation(_settings);

            SetupResult result = YakimaTankSetupService.Generate(_settings, confirmation);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.RestoredPrevious, Is.True, result.Error);
            Assert.That(result.RestoreErrors, Is.Empty);
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before),
                "旧 Prefab が復元されていない");
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath + ".meta"), Is.EqualTo(metaBefore),
                "メタ情報が復元されていない");
            Assert.That(AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath), Is.EqualTo(guid));
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            Assert.That(prefab.transform.Find("UserMarker/Inner"), Is.Not.Null);
            // 対応は未確定のままなので、次回も明示上書きが要る。
            Assert.That(YakimaTankSetupService.Plan(_settings).RequiresExplicitOverwrite, Is.True);
        }

        [Test]
        public void 管理外の子を失う生成は中止して前の成果物へ戻す()
        {
            GenerateOrFail();
            AddUnmanagedChild();
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);
            YakimaTankSetupService.BeforeSaveForTests = root =>
            {
                Transform marker = root.transform.Find("UserMarker");
                Object.DestroyImmediate(marker.gameObject);
            };

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error, Does.Contain("管理外の子"));
            Assert.That(result.RestoredPrevious, Is.True, result.Error);
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before));
        }

        [Test]
        public void 復元失敗は退避先と一緒に報告し成功扱いにしない()
        {
            GenerateOrFail();
            YakimaTankSetupService.AfterSaveForTests =
                _ => throw new InvalidOperationException("テストの失敗");
            YakimaTankSetupService.BeforeRestoreForTests = targetPath =>
            {
                if (targetPath == _settings.outputPrefabPath)
                {
                    throw new InvalidOperationException("復元のテストの失敗");
                }
            };
            _settings.mass = 1f;

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.RestoredPrevious, Is.False);
            Assert.That(result.RestoreErrors.Any(error =>
                error.Contains(_settings.outputPrefabPath) && error.Contains("退避先")), Is.True,
                "復元失敗に退避先が出ていない: " + string.Join("; ", result.RestoreErrors));
        }

        [Test]
        public void 計画は開いているシーンで旧出力を参照する配置を示す()
        {
            GenerateOrFail();
            MakeLegacy();
            Scene scene = TestWorkspace.OpenEmptyScene();
            try
            {
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
                var container = new GameObject("YakimaTankPlacement_test");
                SceneManager.MoveGameObjectToScene(container, scene);
                GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                instance.transform.SetParent(container.transform, false);

                YakimaTankGenerationPlan plan = YakimaTankSetupService.Plan(_settings);

                Assert.That(plan.PlacementReferences.Any(reference =>
                    reference.Contains("YakimaTankPlacement_test")), Is.True,
                    "配置の参照が計画に出ていない: " + plan.Describe());
            }
            finally
            {
                TestWorkspace.OpenEmptyScene();
            }
        }
    }
}
