using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UdonSharpEditor;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.Udon;
using VRC.Udon.Common;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>
    /// 保存後の検査（2A-5 の保存後分、レビュー M2）。保存前の検査が通った後に裏の Udon だけをずらして保存し、
    /// 表示輪の添字ごとの対応と、書かれていない既定値・読めない値の区別を確かめる。
    /// </summary>
    public class YakimaTankSavedInspectionTests
    {
        private TestWorkspace _workspace;
        private YakimaTankSetupSettingsV0_8 _settings;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _settings = _workspace.CreateSettings(_workspace.CreateModel());
            YakimaTankSetupService.BeforeSaveForTests = null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            YakimaTankSetupService.BeforeSaveForTests = null;
            yield return TestWorkspace.WaitForDelayCalls();
            _workspace.Dispose();
        }

        private static UdonBehaviour Backing<T>(GameObject root)
        {
            return root.GetComponentsInChildren<UdonBehaviour>(true).Single(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(T));
        }

        /// <summary>保存前の検査の後に、走行の演出の Udon の値を変えて裏の Udon へ写す。</summary>
        private static void ChangeEffectsBeforeSave(Action<YakimaTankVehicleEffects> change)
        {
            YakimaTankSetupService.BeforeSaveForTests = root =>
            {
                var effects = (YakimaTankVehicleEffects)UdonSharpEditorUtility.GetProxyBehaviour(Backing<YakimaTankVehicleEffects>(root));
                change(effects);
                UdonSharpEditorUtility.CopyProxyToUdon(effects);
            };
        }

        /// <summary>保存前の検査の後に、裏の Udon の変数を別の型の値に置き換える（読み出し不良）。</summary>
        private static void BreakBeforeSave<T>(string name)
        {
            YakimaTankSetupService.BeforeSaveForTests = root =>
            {
                UdonBehaviour udon = Backing<T>(root);
                udon.publicVariables.RemoveVariable(name);
                Assert.That(udon.publicVariables.TryAddVariable(new UdonVariable<string>(name, "broken")), Is.True, "壊した値を置けない（判定にならない）");
            };
        }

        private void AssertStoppedAt(string field)
        {
            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False, "保存後の検査が見逃した");
            Assert.That(result.Error, Does.Contain("保存した Prefab").And.Contain(field), result.Error);
        }

        private static void Swap<T>(T[] items, int a, int b)
        {
            (items[a], items[b]) = (items[b], items[a]);
        }

        [Test]
        public void 保存した表示転輪の左右が入れ替わっていたら生成を止める()
        {
            // 左右は同じ数・同じ半径で、左右の間隔の半分も変わらないので、数と範囲だけの検査では通ってしまう。
            ChangeEffectsBeforeSave(effects =>
            {
                (effects.leftRoadWheels, effects.rightRoadWheels) = (effects.rightRoadWheels, effects.leftRoadWheels);
                (effects.leftRoadWheelRadii, effects.rightRoadWheelRadii) = (effects.rightRoadWheelRadii, effects.leftRoadWheelRadii);
            });

            AssertStoppedAt(nameof(YakimaTankVehicleEffects.leftRoadWheels));
        }

        [Test]
        public void 保存した表示転輪の添字が入れ替わっていたら生成を止める()
        {
            // 同じ名前「Wheel」の兄弟同士の入れ替え。名前では区別できない。
            ChangeEffectsBeforeSave(effects => Swap(effects.leftRoadWheels, 0, 2));

            AssertStoppedAt(nameof(YakimaTankVehicleEffects.leftRoadWheels));
        }

        [Test]
        public void 保存した物理輪の添字が入れ替わっていたら生成を止める()
        {
            ChangeEffectsBeforeSave(effects => Swap(effects.rightPhysicsWheels, 0, 1));

            AssertStoppedAt(nameof(YakimaTankVehicleEffects.rightPhysicsWheels));
        }

        [Test]
        public void 保存した基準中心の値が違っていたら生成を止める()
        {
            ChangeEffectsBeforeSave(effects => effects.leftRoadWheelCenters[1] += new Vector3(0f, 0.05f, 0f));

            AssertStoppedAt(nameof(YakimaTankVehicleEffects.leftRoadWheelCenters));
        }

        [Test]
        public void 保存した表示輪の値が読めなければ既定値で補わず生成を止める()
        {
            BreakBeforeSave<YakimaTankVehicleEffects>(nameof(YakimaTankVehicleEffects.leftRoadWheelCenters));

            AssertStoppedAt(nameof(YakimaTankVehicleEffects.leftRoadWheelCenters));
        }

        [Test]
        public void 追加輪が異なる型のnullなら空配列として扱わない()
        {
            string name = nameof(YakimaTankVehicleEffects.leftExtraWheels);
            YakimaTankSetupService.BeforeSaveForTests = root =>
            {
                UdonBehaviour effects = Backing<YakimaTankVehicleEffects>(root);
                effects.publicVariables.RemoveVariable(name);
                Assert.That(effects.publicVariables.TryAddVariable(new UdonVariable<float[]>(name, null)), Is.True);
            };

            AssertStoppedAt(name);
        }

        [Test]
        public void 保存した砲口の位置がずれていたら生成を止める()
        {
            YakimaTankSetupService.BeforeSaveForTests = root => Weapon(root).muzzle.position += new Vector3(0f, 0f, 0.1f);

            AssertStoppedAt(nameof(YakimaTankWeaponSync.muzzle));
        }

        [Test]
        public void 保存した砲口が同じ位置でも砲身の子でなければ生成を止める()
        {
            YakimaTankSetupService.BeforeSaveForTests = root =>
            {
                YakimaTankWeaponSync weapon = Weapon(root);
                Transform other = new GameObject("Other").transform;
                other.SetParent(weapon.turret, false);
                other.position = weapon.muzzle.position;
                weapon.muzzle = other;
                UdonSharpEditorUtility.CopyProxyToUdon(weapon);
            };

            AssertStoppedAt(nameof(YakimaTankWeaponSync.muzzle));
        }

        private static YakimaTankWeaponSync Weapon(GameObject root)
        {
            return (YakimaTankWeaponSync)UdonSharpEditorUtility.GetProxyBehaviour(Backing<YakimaTankWeaponSync>(root));
        }

        [Test]
        public void 保存した同期の初期値が読めなければ既定値で補わず生成を止める()
        {
            BreakBeforeSave<YakimaTankVehicleSync>(nameof(YakimaTankVehicleSync.syncEpoch));

            AssertStoppedAt(nameof(YakimaTankVehicleSync.syncEpoch));
        }

        [Test]
        public void 保存した同期の初期値が書かれていなければ既定値とみなして生成できる()
        {
            // UdonSharp が既定値と同じ値を書かない場合。読み出し不良とは区別する。
            YakimaTankSetupService.BeforeSaveForTests = root =>
                Backing<YakimaTankVehicleSync>(root).publicVariables.RemoveVariable(nameof(YakimaTankVehicleSync.syncEpoch));

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.True, result.Error);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            Assert.That(Backing<YakimaTankVehicleSync>(prefab).publicVariables.VariableSymbols, Has.No.Member(nameof(YakimaTankVehicleSync.syncEpoch)),
                "書かれていない状態で保存されていない（判定にならない）");
        }
    }
}
