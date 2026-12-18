using System;
using System.Collections;
using System.Linq;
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
