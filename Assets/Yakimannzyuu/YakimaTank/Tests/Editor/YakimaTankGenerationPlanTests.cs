using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>共通生成計画（1C）。計画の作成は書き込まず、画面と連携が同じ計画を見ることを固定する。</summary>
    public class YakimaTankGenerationPlanTests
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
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            yield return TestWorkspace.WaitForDelayCalls();
            _workspace.Dispose();
        }

        private Dictionary<string, string> Snapshot()
        {
            return Directory.GetFiles(_workspace.Folder, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path.Replace('\\', '/'), path => TestWorkspace.Hash(path));
        }

        [Test]
        public void 計画の作成でアセット差分がなく同じ入力で同じ計画になる()
        {
            Dictionary<string, string> before = Snapshot();

            YakimaTankGenerationPlan plan = YakimaTankSetupService.Plan(_settings);
            YakimaTankGenerationPlan again = YakimaTankSetupService.Plan(_settings);

            Assert.That(Snapshot(), Is.EqualTo(before), "計画の作成でアセットが変わった");
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), Is.Null,
                "計画の作成で出力 Prefab が作られた");
            Assert.That(again.Describe(), Is.EqualTo(plan.Describe()), "同じ入力で計画が違う");
            Assert.That(plan.CanWrite, Is.True, plan.Describe());
            Assert.That(plan.OutputExists, Is.False);
            Assert.That(plan.Ownership, Is.EqualTo(YakimaTankGenerationOwnership.None));
            Assert.That(plan.FrontStageWrites, Is.Empty, "直接生成の計画に前段の書き込みがある");
            Assert.That(plan.Changes.Any(c =>
                c.Kind == YakimaTankGenerationChangeKind.Create &&
                c.Target == YakimaTankGenerationTargetKind.Prefab &&
                c.Path == _settings.outputPrefabPath), Is.True, "Prefab の作成候補がない");
            Assert.That(plan.Changes.Count(c => c.Target == YakimaTankGenerationTargetKind.Material),
                Is.EqualTo(3), "単色材質3種の作成候補がない");
        }

        [Test]
        public void 診断にErrorがある計画は書き込み不可を示す()
        {
            _settings.outputPrefabPath = AssetDatabase.GetAssetPath(_model);

            YakimaTankGenerationPlan plan = YakimaTankSetupService.Plan(_settings);

            Assert.That(plan.Diagnostics.Any(d => d.Severity == SetupSeverity.Error), Is.True);
            Assert.That(plan.CanWrite, Is.False, "Error があるのに書き込める計画になっている");
        }

        [Test]
        public void 出力先に別物のPrefabがある計画は競合と帰属を示す()
        {
            AssetDatabase.CreateFolder(_workspace.Folder, "Generated");
            var plain = new GameObject("Plain");
            PrefabUtility.SaveAsPrefabAsset(plain, _settings.outputPrefabPath);
            Object.DestroyImmediate(plain);
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);

            YakimaTankGenerationPlan plan = YakimaTankSetupService.Plan(_settings);

            Assert.That(plan.OutputExists, Is.True);
            Assert.That(plan.Ownership, Is.EqualTo(YakimaTankGenerationOwnership.Other));
            Assert.That(plan.Conflicts.Any(c => c.Path == _settings.outputPrefabPath), Is.True,
                "競合が出ていない");
            Assert.That(plan.CanWrite, Is.False);
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before),
                "計画の作成で既存の Prefab が変わった");
        }

        [Test]
        public void 計画の候補が実際に生成したときの記録と対応する()
        {
            YakimaTankGenerationPlan plan = YakimaTankSetupService.Plan(_settings);

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.True, result.Error);
            var recorded = new HashSet<string>(result.Created.Concat(result.Updated));
            foreach (YakimaTankGenerationChange change in plan.Changes.Where(c =>
                         c.Target == YakimaTankGenerationTargetKind.Hierarchy ||
                         c.Target == YakimaTankGenerationTargetKind.TrackController))
            {
                Assert.That(recorded, Does.Contain(change.Path),
                    "計画の候補が生成の記録にない: " + change);
                Assert.That(change.Kind, Is.EqualTo(YakimaTankGenerationChangeKind.Create),
                    "初回生成なのに作成候補でない: " + change);
            }

            foreach (YakimaTankGenerationChange change in plan.Changes.Where(c =>
                         c.Target == YakimaTankGenerationTargetKind.Prefab ||
                         c.Target == YakimaTankGenerationTargetKind.Material))
            {
                Assert.That(AssetDatabase.LoadMainAssetAtPath(change.Path), Is.Not.Null,
                    "計画の候補のアセットが生成後にない: " + change);
            }

            // 生成後の計画は、既存の生成物を更新する形になり、材質は使い回すので候補に出ない。
            YakimaTankGenerationPlan after = YakimaTankSetupService.Plan(_settings);
            Assert.That(after.OutputExists, Is.True);
            Assert.That(after.Ownership, Is.EqualTo(YakimaTankGenerationOwnership.Generated));
            Assert.That(after.CanWrite, Is.True, after.Describe());
            Assert.That(after.Changes.Any(c =>
                c.Target == YakimaTankGenerationTargetKind.Prefab &&
                c.Kind == YakimaTankGenerationChangeKind.Update), Is.True);
            Assert.That(after.Changes.Any(c => c.Target == YakimaTankGenerationTargetKind.Material),
                Is.False, "既存の材質が候補に出ている");
            Assert.That(after.Changes.Any(c =>
                c.Target == YakimaTankGenerationTargetKind.Hierarchy &&
                c.Kind == YakimaTankGenerationChangeKind.Create), Is.False,
                "生成済みなのに階層の作成候補がある: " + after.Describe());
        }

        [Test]
        public void 画面経由と直接生成で同じ計画を見る()
        {
            AssetDatabase.SaveAssetIfDirty(_settings);

            YakimaTankGenerationPlan direct = YakimaTankSetupService.Plan(_settings);
            YakimaTankGenerationPlan screen = YakimaTankTrackClipSetup.PlanVehicle(
                _settings, null, null, root: _workspace.Folder);

            Assert.That(screen.Describe(), Is.EqualTo(direct.Describe()),
                "画面経由と直接生成で計画が違う");
        }

        [Test]
        public void 画面経由の計画は前段の設定保存を分けて示す()
        {
            EditorUtility.SetDirty(_settings);

            YakimaTankGenerationPlan screen = YakimaTankTrackClipSetup.PlanVehicle(
                _settings, null, null, root: _workspace.Folder);
            YakimaTankGenerationPlan direct = YakimaTankSetupService.Plan(_settings);

            Assert.That(screen.FrontStageWrites.Any(c =>
                c.Target == YakimaTankGenerationTargetKind.Settings &&
                c.Path == AssetDatabase.GetAssetPath(_settings)), Is.True,
                "前段の設定保存が計画に出ていない");
            Assert.That(direct.FrontStageWrites, Is.Empty);
            Assert.That(screen.Changes.Select(c => c.ToString()),
                Is.EqualTo(direct.Changes.Select(c => c.ToString())),
                "生成本体の候補が経路で違う");
            Assert.That(screen.Diagnostics.Select(d => d.ToString()),
                Is.EqualTo(direct.Diagnostics.Select(d => d.ToString())),
                "診断が経路で違う");
        }
        [Test]
        public void 計画が書き込み不可なら生成も書き込まず計画の診断を返す()
        {
            AssetDatabase.CreateFolder(_workspace.Folder, "Generated");
            var plain = new GameObject("Plain");
            PrefabUtility.SaveAsPrefabAsset(plain, _settings.outputPrefabPath);
            Object.DestroyImmediate(plain);
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);
            YakimaTankGenerationPlan plan = YakimaTankSetupService.Plan(_settings);
            Assert.That(plan.CanWrite, Is.False, plan.Describe());

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Diagnostics.Select(d => d.ToString()),
                Is.EqualTo(plan.Diagnostics.Select(d => d.ToString())),
                "生成の診断が計画の診断と違う");
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before),
                "書き込み不可の計画で既存の Prefab が変わった");
            Assert.That(result.Created, Is.Empty);
            Assert.That(result.Updated, Is.Empty);
            Assert.That(result.Removed, Is.Empty);
        }

        [Test]
        public void 検証Errorの生成は計画と同じ診断で止まる()
        {
            _settings.body = null;
            YakimaTankGenerationPlan plan = YakimaTankSetupService.Plan(_settings);
            Assert.That(plan.CanWrite, Is.False, plan.Describe());

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Diagnostics.Select(d => d.ToString()),
                Is.EqualTo(plan.Diagnostics.Select(d => d.ToString())));
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), Is.Null,
                "Error があるのに出力 Prefab が作られた");
        }

        [UnityTest]
        public IEnumerator Controllerだけ残った出力先は競合になりリセットの後は新規作成の計画に戻る()
        {
            SetupResult generated = YakimaTankSetupService.Generate(_settings);
            Assert.That(generated.Succeeded, Is.True, generated.Error);
            yield return TestWorkspace.WaitForDelayCalls();
            AssetDatabase.DeleteAsset(_settings.outputPrefabPath);
            Assert.That(YakimaTankSetupService.Plan(_settings).Conflicts.Select(conflict => conflict.Path),
                Has.Member(YakimaTankTrackDisplay.ControllerPath(_settings.outputPrefabPath)));
            YakimaTankOutputOccupancy.TrashForTests = AssetDatabase.DeleteAsset;
            try
            {
                YakimaTankOutputResetResult result = YakimaTankOutputOccupancy.Reset(
                    YakimaTankOutputOccupancy.Evaluate(_settings, _settings.outputPrefabPath));
                Assert.That(result.Succeeded, Is.True, result.Error);
            }
            finally
            {
                YakimaTankOutputOccupancy.TrashForTests = null;
            }

            YakimaTankGenerationPlan after = YakimaTankSetupService.Plan(_settings);
            Assert.That(after.Conflicts, Is.Empty);
            Assert.That(after.CanWrite, Is.True, after.Describe());
            Assert.That(after.Ownership, Is.EqualTo(YakimaTankGenerationOwnership.None));
        }
    }
}
