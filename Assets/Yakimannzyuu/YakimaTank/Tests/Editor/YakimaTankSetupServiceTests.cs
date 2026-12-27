using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using VRC.Udon;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    public class YakimaTankSetupServiceTests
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
            YakimaTankSetupService.BeforeSaveForTests = null;
            YakimaTankSetupService.AfterSaveForTests = null;
            YakimaTankSetupService.AfterTrackControllerSaveForTests = null;
            YakimaTankSetupService.BeforeRestoreForTests = null;
            yield return TestWorkspace.WaitForDelayCalls();
            _workspace.Dispose();
        }

        private GameObject GenerateOrFail()
        {
            SetupResult result = YakimaTankSetupService.Generate(_settings);
            Assert.That(result.Succeeded, Is.True, result.Error);
            return AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
        }

        private static UdonBehaviour Vehicle(GameObject root)
        {
            return root.GetComponents<UdonBehaviour>().Single(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankVehicle));
        }

        private static T Value<T>(UdonBehaviour udon, string name)
        {
            Assert.That(udon.publicVariables.TryGetVariableValue(name, out T value), Is.True, name + " が Udon に入っていない");
            return value;
        }

        private static long LocalId(Object target)
        {
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(target, out _, out long localId);
            return localId;
        }

        [Test]
        public void 生成すると元のモデルの入れ子とRigidbodyとWheelColliderと車両のUdonがそろう()
        {
            GameObject prefab = GenerateOrFail();

            Assert.That(prefab.GetComponentsInChildren<Rigidbody>(true), Has.Length.EqualTo(1));
            Assert.That(prefab.GetComponentsInChildren<WheelCollider>(true), Has.Length.EqualTo(6));
            Assert.That(prefab.transform.Find("Colliders/Body").GetComponent<BoxCollider>(), Is.Not.Null);
            Transform model = prefab.transform.Find(YakimaTankSetupService.ModelName);
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(model.gameObject), Is.SameAs(_model));
            UdonBehaviour vehicle = Vehicle(prefab);
            Assert.That(Value<float>(vehicle, nameof(YakimaTankVehicle.mass)), Is.EqualTo(_settings.mass));
            Assert.That(Value<WheelCollider[]>(vehicle, nameof(YakimaTankVehicle.leftWheels)), Has.Length.EqualTo(3));
            Assert.That(Value<Rigidbody>(vehicle, nameof(YakimaTankVehicle.body)), Is.SameAs(prefab.GetComponent<Rigidbody>()));
        }

        [Test]
        public void 出力先がこのツールで作っていないPrefabなら生成せずファイルも変えない()
        {
            AssetDatabase.CreateFolder(_workspace.Folder, "Generated");
            var plain = new GameObject("Plain");
            PrefabUtility.SaveAsPrefabAsset(plain, _settings.outputPrefabPath);
            Object.DestroyImmediate(plain);
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Diagnostics.Any(d => d.Severity == SetupSeverity.Error && d.Field == nameof(YakimaTankSetupSettingsV0_8.outputPrefabPath)), Is.True);
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before));
        }

        [Test]
        public void 生成し直しても利用者が足したほかの入れ子のPrefabは消さない()
        {
            GenerateOrFail();
            GameObject decoration = _workspace.CreateModel("Decoration");
            GameObject contents = PrefabUtility.LoadPrefabContents(_settings.outputPrefabPath);
            PrefabUtility.InstantiatePrefab(decoration, contents.transform);
            PrefabUtility.SaveAsPrefabAsset(contents, _settings.outputPrefabPath);
            PrefabUtility.UnloadPrefabContents(contents);

            GameObject second = GenerateOrFail();

            Transform kept = second.transform.Find("Decoration");
            Assert.That(kept, Is.Not.Null, "足した入れ子の Prefab が消えた");
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(kept.gameObject), Is.SameAs(decoration));
        }

        [Test]
        public void 生成は開いているシーンを未保存にしない()
        {
            Scene scene = TestWorkspace.OpenEmptyScene();
            try
            {
                Assert.That(EditorSceneManager.SaveScene(scene, _workspace.Folder + "/Open.unity"), Is.True);

                GenerateOrFail();
                Assert.That(scene.isDirty, Is.False, "新しく作るときに未保存になった");
                GenerateOrFail();
                Assert.That(scene.isDirty, Is.False, "作り直すときに未保存になった");
            }
            finally
            {
                TestWorkspace.OpenEmptyScene();
            }
        }

        [Test]
        public void 生成したUdonの同期方式はスクリプトの指定と同じ()
        {
            // ずれていると、シーンを開いたときに UdonSharp がインスタンスの側で直し、手の変更と同じ上書きが残る。
            GameObject prefab = GenerateOrFail();

            // ルートの車両の Udon と同期の Udon は、同じ GameObject なので Manual にそろえる。
            Assert.That(Vehicle(prefab).SyncMethod, Is.EqualTo(VRC.SDKBase.Networking.SyncType.Manual));
            Assert.That(Udon<YakimaTankVehicleSync>(prefab).SyncMethod, Is.EqualTo(VRC.SDKBase.Networking.SyncType.Manual));
            Assert.That(Udon<YakimaTankLife>(prefab).SyncMethod, Is.EqualTo(VRC.SDKBase.Networking.SyncType.Manual));
            Assert.That(Udon<YakimaTankControlState>(prefab).SyncMethod, Is.EqualTo(VRC.SDKBase.Networking.SyncType.None));
            Assert.That(Udon<YakimaTankBoarding>(prefab).SyncMethod, Is.EqualTo(VRC.SDKBase.Networking.SyncType.None));
            // 座席は NoVariableSync。U# はそれを Continuous にそろえる（変数は送らない）。
            Assert.That(Udon<YakimaTankSeat>(prefab).SyncMethod, Is.EqualTo(VRC.SDKBase.Networking.SyncType.Continuous));
        }

        private static UdonBehaviour Udon<T>(GameObject root)
        {
            return root.GetComponentsInChildren<UdonBehaviour>(true).Single(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(T));
        }

        [Test]
        public void 同期のUdonはルートに1つで車両と座席と車体と物理の形の参照がそろい車両と座席からも指される()
        {
            GameObject prefab = GenerateOrFail();
            UdonBehaviour sync = Udon<YakimaTankVehicleSync>(prefab);

            Assert.That(sync.gameObject, Is.SameAs(prefab), "ルート（所有権の単位）");
            Assert.That(Reference(sync, nameof(YakimaTankVehicleSync.vehicle)), Is.SameAs(Vehicle(prefab)));
            Assert.That(Reference(sync, nameof(YakimaTankVehicleSync.seat)), Is.SameAs(Udon<YakimaTankSeat>(prefab)));
            Assert.That(Reference(sync, nameof(YakimaTankVehicleSync.body)), Is.SameAs(prefab.GetComponent<Rigidbody>()));
            Collider[] shapes = Value<Collider[]>(sync, nameof(YakimaTankVehicleSync.physicsColliders));
            Collider[] expected = new Collider[] { prefab.transform.Find("Colliders/Body").GetComponent<BoxCollider>() }
                .Concat(prefab.GetComponentsInChildren<WheelCollider>(true)).ToArray();
            Assert.That(shapes, Is.EquivalentTo(expected), "車体のコライダーと全部の WheelCollider（乗車の判定は入れない）");
            Assert.That(Reference(Vehicle(prefab), nameof(YakimaTankVehicle.sync)), Is.SameAs(sync));
            Assert.That(Reference(Udon<YakimaTankSeat>(prefab), nameof(YakimaTankSeat.sync)), Is.SameAs(sync));
            Assert.That(Value<float>(sync, nameof(YakimaTankVehicleSync.sendInterval)), Is.EqualTo(_settings.sendInterval));
        }

        [Test]
        public void 生成したPrefabには同期形式3の記録が付き同期のUdonに回転数の計算値が入る()
        {
            _settings.engineFullLoadSpeed = 5f;
            GameObject prefab = GenerateOrFail();
            UdonBehaviour sync = Udon<YakimaTankVehicleSync>(prefab);
            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);

            Assert.That(YakimaTankGenerationPlan.HasSyncFormat3Record(prefab), Is.True, "旧形式の生成物と見分ける記録");
            Assert.That(Value<float>(sync, nameof(YakimaTankVehicleSync.engineFullLoadSpeed)), Is.EqualTo(5f));
            Assert.That(Value<float>(sync, nameof(YakimaTankVehicleSync.halfTrackWidth)),
                Is.EqualTo(Value<float>(effects, nameof(YakimaTankVehicleEffects.halfTrackWidth))).Within(1e-6f),
                "所有側と表示側で同じ間隔の半分を使う");
            // 既定値と同じ値は裏の Udon に書かれないことがある。書かれていれば形式3・拡張値0のはず。
            if (sync.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleSync.syncFormat), out byte format))
            {
                Assert.That(format, Is.EqualTo(YakimaTankVehicleSync.SyncFormat));
            }

            foreach (string name in new[]
                     {
                         nameof(YakimaTankVehicleSync.syncThrottle), nameof(YakimaTankVehicleSync.syncSteer),
                         nameof(YakimaTankVehicleSync.syncBrake), nameof(YakimaTankVehicleSync.syncEngineRpm)
                     })
            {
                if (sync.publicVariables.TryGetVariableValue(name, out float value))
                {
                    Assert.That(value, Is.EqualTo(0f), name);
                }
            }
        }

        [Test]
        public void 同期のUdonは接触に使う車体のBoxColliderを参照し接触の値が入る()
        {
            _settings.contactStopRate = 12f;
            _settings.contactPushStrength = 25f;
            _settings.contactMaxPushAcceleration = 4f;
            GameObject prefab = GenerateOrFail();
            UdonBehaviour sync = Udon<YakimaTankVehicleSync>(prefab);

            Assert.That(Reference(sync, nameof(YakimaTankVehicleSync.bodyCollider)), Is.SameAs(prefab.transform.Find("Colliders/Body").GetComponent<BoxCollider>()));
            Assert.That(Value<float>(sync, nameof(YakimaTankVehicleSync.contactStopRate)), Is.EqualTo(12f));
            Assert.That(Value<float>(sync, nameof(YakimaTankVehicleSync.contactPushStrength)), Is.EqualTo(25f));
            Assert.That(Value<float>(sync, nameof(YakimaTankVehicleSync.contactMaxPushAcceleration)), Is.EqualTo(4f));
        }

        private static Object Reference(UdonBehaviour udon, string name)
        {
            Assert.That(udon.publicVariables.TryGetVariableValue(name, out object value), Is.True, name + " が Udon に入っていない");
            return value as Object;
        }

        private Transform Turret(GameObject prefab)
        {
            return prefab.transform.Find(YakimaTankSetupService.ModelName + "/" + TestWorkspace.TurretPath);
        }

        [Test]
        public void 座席はルートの下で砲塔の下の位置の参照にずらしを足した所に車体と同じ向きで置く()
        {
            _settings.seatOffset = new Vector3(0.1f, 0.2f, -0.3f);
            GameObject prefab = GenerateOrFail();
            UdonBehaviour seatUdon = Udon<YakimaTankSeat>(prefab);
            Transform seat = seatUdon.transform;
            var anchor = (Transform)Reference(seatUdon, nameof(YakimaTankSeat.seatAnchor));

            Assert.That(seat.parent, Is.SameAs(prefab.transform), "座席は砲塔と一緒に回らない");
            Assert.That(anchor.parent, Is.SameAs(Turret(prefab)), "位置の参照は砲塔の下");
            Assert.That(Vector3.Distance(prefab.transform.InverseTransformPoint(anchor.position), new Vector3(0f, TestWorkspace.TurretTop, 0f)), Is.LessThan(1e-3f),
                "位置の参照は砲塔の上面の中央");
            Assert.That(Quaternion.Angle(anchor.rotation, prefab.transform.rotation), Is.LessThan(0.01f), "位置の参照の向きは、砲塔が 0 度のとき車体と同じ");
            Vector3 expected = new Vector3(0f, TestWorkspace.TurretTop, 0f) + _settings.seatOffset;
            Assert.That(Vector3.Distance(prefab.transform.InverseTransformPoint(seat.position), expected), Is.LessThan(1e-3f));
            Assert.That(Quaternion.Angle(seat.rotation, prefab.transform.rotation), Is.LessThan(0.01f));
        }

        [Test]
        public void 砲塔の対応がなければ生成しない()
        {
            _settings.FirstTurret.turret = null;
            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Diagnostics.Any(d => d.Severity == SetupSeverity.Error && d.Field == YakimaTankSetupValidator.TurretField), Is.True);
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), Is.Null);
        }

        [Test]
        public void 砲塔のリストが空なら生成しない()
        {
            _settings.turrets = new YakimaTankTurretEntry[0];
            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Diagnostics.Any(d => d.Severity == SetupSeverity.Error && d.Field == nameof(YakimaTankSetupSettingsV0_8.turrets)), Is.True);
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), Is.Null);
        }

        [Test]
        public void 別出力へ再生成した車両は最初の出力と構成と参照が同じ()
        {
            string[] current = Describe(GenerateOrFail());
            _settings.outputPrefabPath = _workspace.Folder + "/Generated/Other.prefab";

            string[] other = Describe(GenerateOrFail());

            Assert.That(other, Is.EqualTo(current));
        }

        /// <summary>
        /// 生成した車両の構成（階層・姿勢・部品）と、Udon の公開の値（参照は車両の中のパス）を書き出す。ルートの名前と出力先は含めない。
        /// </summary>
        private static string[] Describe(GameObject root)
        {
            string PathOf(Object target)
            {
                Transform transform = target is Component component ? component.transform : (target as GameObject)?.transform;
                if (transform == null)
                {
                    return target.GetType().Name + ":" + target.name;
                }

                string path = transform == root.transform ? "." : transform.IsChildOf(root.transform) ? YakimaTankModelPaths.GetPath(transform, root.transform) : "outside:" + transform.name;
                return path + "#" + target.GetType().Name;
            }

            string Text(object value)
            {
                switch (value)
                {
                    case null:
                        return "null";
                    case Object unityObject:
                        return unityObject == null ? "missing" : PathOf(unityObject);
                    case Array array:
                        return "[" + string.Join(", ", array.Cast<object>().Select(Text)) + "]";
                    case Vector3 vector:
                        return vector.ToString("F4");
                    case Quaternion rotation:
                        return rotation.ToString("F4");
                    case float number:
                        return number.ToString("R");
                    default:
                        return value.ToString();
                }
            }

            var lines = root.GetComponentsInChildren<Transform>(true)
                .Select(t => $"{PathOf(t)} {Text(t.localPosition)} {Text(t.localRotation)} {Text(t.localScale)} active={t.gameObject.activeSelf} layer={t.gameObject.layer} " +
                             $"[{string.Join(", ", t.GetComponents<Component>().Select(c => c == null ? "missing" : c.GetType().Name))}]")
                .ToList();
            foreach (UdonBehaviour udon in root.GetComponentsInChildren<UdonBehaviour>(true))
            {
                string owner = PathOf(udon) + ":" + UdonSharpEditorUtility.GetUdonSharpBehaviourType(udon)?.Name + ":" + udon.SyncMethod;
                foreach (string symbol in udon.publicVariables.VariableSymbols.OrderBy(s => s, StringComparer.Ordinal))
                {
                    udon.publicVariables.TryGetVariableValue(symbol, out object value);
                    lines.Add(owner + "." + symbol + " = " + Text(value));
                }
            }

            return lines.ToArray();
        }

        [Test]
        public void 武器の同期のUdonはルートの子のWeaponに1つでManualで砲塔と砲身と砲口と車体の同期と座席を指し座席からも指される()
        {
            GameObject prefab = GenerateOrFail();
            UdonBehaviour weapon = Udon<YakimaTankWeaponSync>(prefab);
            Transform turret = Turret(prefab);

            Assert.That(weapon.transform.parent, Is.SameAs(prefab.transform), "ルートの子（車体とは別の所有権の領域）");
            Assert.That(weapon.gameObject.name, Is.EqualTo(YakimaTankSetupService.WeaponName));
            Assert.That(weapon.SyncMethod, Is.EqualTo(VRC.SDKBase.Networking.SyncType.Manual));
            Assert.That(Reference(weapon, nameof(YakimaTankWeaponSync.vehicleSync)), Is.SameAs(Udon<YakimaTankVehicleSync>(prefab)));
            Assert.That(Reference(weapon, nameof(YakimaTankWeaponSync.seat)), Is.SameAs(Udon<YakimaTankSeat>(prefab)));
            Assert.That(Reference(weapon, nameof(YakimaTankWeaponSync.control)), Is.SameAs(Udon<YakimaTankControlState>(prefab)));
            Assert.That(Reference(weapon, nameof(YakimaTankWeaponSync.turret)), Is.SameAs(turret));
            Assert.That(Reference(weapon, nameof(YakimaTankWeaponSync.barrel)), Is.SameAs(turret.Find("Barrel")));
            Assert.That(Reference(Udon<YakimaTankSeat>(prefab), nameof(YakimaTankSeat.weapon)), Is.SameAs(weapon));
            Assert.That(Value<Vector3>(weapon, nameof(YakimaTankWeaponSync.turretAxis)), Is.EqualTo(Vector3.up), "砲塔の左右の軸は車体の上");
            Assert.That(Value<Vector3>(weapon, nameof(YakimaTankWeaponSync.barrelAxis)), Is.EqualTo(Vector3.right), "砲身の上下の軸は車体の右");
            Assert.That(Value<float>(weapon, nameof(YakimaTankWeaponSync.reloadTime)), Is.EqualTo(_settings.reloadTime));
        }

        [Test]
        public void 生存の状態のUdonはルートに1つで車両と車体の同期と座席と武器を指しそれらと命中用のトリガーからも指されHPと復活の値が入る()
        {
            _settings.maxHealth = 80f;
            _settings.damage = 20f;
            _settings.respawnDelay = 7f;
            GameObject prefab = GenerateOrFail();
            UdonBehaviour life = Udon<YakimaTankLife>(prefab);
            UdonBehaviour sync = Udon<YakimaTankVehicleSync>(prefab);
            UdonBehaviour seat = Udon<YakimaTankSeat>(prefab);
            UdonBehaviour weapon = Udon<YakimaTankWeaponSync>(prefab);

            Assert.That(life.gameObject, Is.SameAs(prefab), "ルート（車体の所有権の単位）");
            Assert.That(Reference(life, nameof(YakimaTankLife.vehicle)), Is.SameAs(Vehicle(prefab)));
            Assert.That(Reference(life, nameof(YakimaTankLife.vehicleSync)), Is.SameAs(sync));
            Assert.That(Reference(life, nameof(YakimaTankLife.seat)), Is.SameAs(seat));
            Assert.That(Reference(life, nameof(YakimaTankLife.weapon)), Is.SameAs(weapon));
            Assert.That(Reference(Vehicle(prefab), nameof(YakimaTankVehicle.life)), Is.SameAs(life));
            Assert.That(Reference(seat, nameof(YakimaTankSeat.life)), Is.SameAs(life));
            Assert.That(Reference(weapon, nameof(YakimaTankWeaponSync.life)), Is.SameAs(life));
            Assert.That(Reference(sync, nameof(YakimaTankVehicleSync.weapon)), Is.SameAs(weapon), "撃った車両の武器を一覧から引く");
            foreach (UdonBehaviour hitbox in prefab.GetComponentsInChildren<UdonBehaviour>(true)
                         .Where(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankHitbox)))
            {
                Assert.That(Reference(hitbox, nameof(YakimaTankHitbox.life)), Is.SameAs(life), hitbox.name);
            }

            Assert.That(Value<float>(life, nameof(YakimaTankLife.maxHealth)), Is.EqualTo(80f));
            Assert.That(Value<float>(life, nameof(YakimaTankLife.respawnDelay)), Is.EqualTo(7f));
            Assert.That(Value<float>(weapon, nameof(YakimaTankWeaponSync.damage)), Is.EqualTo(20f), "ダメージは撃つ側の武器が持つ");
        }

        [Test]
        public void HPのバーはルートの下でモデルの上端より上にありコライダーがなく出力先のフォルダの材質を使う()
        {
            GameObject prefab = GenerateOrFail();
            UdonBehaviour life = Udon<YakimaTankLife>(prefab);
            var bar = (Transform)Reference(life, nameof(YakimaTankLife.healthBar));
            var fill = (Transform)Reference(life, nameof(YakimaTankLife.healthFill));

            Assert.That(bar.parent, Is.SameAs(prefab.transform));
            Assert.That(bar.name, Is.EqualTo(YakimaTankSetupService.HealthBarName));
            Assert.That(fill.parent, Is.SameAs(bar));
            Assert.That(YakimaTankBounds.TryGetLocalBounds(prefab.transform.Find(YakimaTankSetupService.ModelName), prefab.transform, out Bounds model), Is.True);
            Assert.That(bar.localPosition.y, Is.EqualTo(model.max.y + YakimaTankSetupService.HealthBarClearance).Within(1e-4f), "モデルの上端より 0.6 m 上");
            Assert.That(bar.localPosition.x, Is.EqualTo(model.center.x).Within(1e-4f));
            Assert.That(bar.localPosition.z, Is.EqualTo(model.center.z).Within(1e-4f));
            Assert.That(bar.GetComponentsInChildren<Collider>(true), Is.Empty, "砲弾と Interact を遮らない");
            Assert.That(fill.localPosition.x, Is.EqualTo(-YakimaTankSetupService.HealthBarWidth * 0.5f).Within(1e-4f), "中身は左端を軸に縮める");
            Assert.That(fill.localPosition.z, Is.LessThan(0f), "中身は背景の手前（頭の方）");
            string folder = System.IO.Path.GetDirectoryName(_settings.outputPrefabPath)?.Replace('\\', '/') + "/";
            Assert.That(AssetDatabase.GetAssetPath(bar.Find(YakimaTankSetupService.HealthBackName).GetComponent<MeshRenderer>().sharedMaterial),
                Is.EqualTo(folder + YakimaTankSetupService.HealthBackMaterialName));
            Assert.That(AssetDatabase.GetAssetPath(fill.GetComponentInChildren<MeshRenderer>().sharedMaterial),
                Is.EqualTo(folder + YakimaTankSetupService.HealthFillMaterialName));
        }

        [Test]
        public void 砲口は砲身の前の端で車体の前を向く()
        {
            GameObject prefab = GenerateOrFail();
            var muzzle = (Transform)Reference(Udon<YakimaTankWeaponSync>(prefab), nameof(YakimaTankWeaponSync.muzzle));

            Assert.That(muzzle.parent, Is.SameAs(Turret(prefab).Find("Barrel")));
            Vector3 position = prefab.transform.InverseTransformPoint(muzzle.position);
            Assert.That(position.z, Is.EqualTo(TestWorkspace.BarrelFront).Within(1e-3f), "砲口の位置 " + position.ToString("F3"));
            Assert.That(Quaternion.Angle(muzzle.rotation, prefab.transform.rotation), Is.LessThan(0.01f));
        }

        [Test]
        public void 命中用のトリガーは車体と砲塔に1つずつのDefaultのトリガーで車体の同期を指し車体の箱は車体のコライダーと同じ大きさ()
        {
            GameObject prefab = GenerateOrFail();
            UdonBehaviour[] hitboxes = prefab.GetComponentsInChildren<UdonBehaviour>(true)
                .Where(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankHitbox)).ToArray();
            UdonBehaviour sync = Udon<YakimaTankVehicleSync>(prefab);

            Assert.That(hitboxes, Has.Length.EqualTo(2));
            Assert.That(hitboxes.Select(h => h.transform.parent), Is.EquivalentTo(new[] { prefab.transform, Turret(prefab) }));
            foreach (UdonBehaviour hitbox in hitboxes)
            {
                var area = hitbox.GetComponent<BoxCollider>();
                Assert.That(area.isTrigger && area.enabled, Is.True, hitbox.name);
                Assert.That(hitbox.gameObject.layer, Is.EqualTo(0), hitbox.name + " は Default");
                Assert.That(Reference(hitbox, nameof(YakimaTankHitbox.vehicle)), Is.SameAs(sync), hitbox.name);
            }

            var body = prefab.transform.Find(YakimaTankSetupService.CollidersName + "/" + YakimaTankSetupService.BodyColliderName).GetComponent<BoxCollider>();
            var bodyHitbox = prefab.transform.Find(YakimaTankSetupService.HitboxName).GetComponent<BoxCollider>();
            Assert.That(bodyHitbox.center, Is.EqualTo(body.center));
            Assert.That(bodyHitbox.size, Is.EqualTo(body.size));
            var turretHitbox = Turret(prefab).Find(YakimaTankSetupService.TurretHitboxName).GetComponent<BoxCollider>();
            Assert.That(Vector3.Distance(turretHitbox.center, Vector3.zero), Is.LessThan(1e-3f), "砲身を除いた砲塔の箱");
            Assert.That(Vector3.Distance(turretHitbox.size, Vector3.one), Is.LessThan(1e-3f), "砲塔の立方体（砲塔の座標）");
        }

        [Test]
        public void 砲弾は武器の下に決まった数の見えない球で武器を指し出力先のフォルダの材質を使う()
        {
            GameObject prefab = GenerateOrFail();
            UdonBehaviour weapon = Udon<YakimaTankWeaponSync>(prefab);
            UdonBehaviour[] shells = prefab.GetComponentsInChildren<UdonBehaviour>(true)
                .Where(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankShell)).ToArray();

            Assert.That(shells, Has.Length.EqualTo(YakimaTankSetupMath.ShellCount(_settings.shellLifetime, _settings.reloadTime)));
            string material = System.IO.Path.GetDirectoryName(_settings.outputPrefabPath)?.Replace('\\', '/') + "/" + YakimaTankSetupService.ShellMaterialName;
            foreach (UdonBehaviour shell in shells)
            {
                Assert.That(shell.transform.IsChildOf(weapon.transform), Is.True, shell.name);
                Assert.That(Reference(shell, nameof(YakimaTankShell.weapon)), Is.SameAs(weapon));
                Assert.That(shell.GetComponent<Collider>(), Is.Null, "砲弾に当たりはない（光線で見る）");
                var renderer = shell.GetComponent<MeshRenderer>();
                Assert.That(renderer.enabled, Is.False, "撃つまで見えない");
                Assert.That(AssetDatabase.GetAssetPath(renderer.sharedMaterial), Is.EqualTo(material));
            }

        }

        [Test]
        public void 砲身の下に名前にMuzzleを含むGameObjectがあればその位置を砲口にする()
        {
            _settings = _workspace.CreateRiggedSettings(_workspace.CreateRiggedModel());
            GameObject prefab = GenerateOrFail();
            var muzzle = (Transform)Reference(Udon<YakimaTankWeaponSync>(prefab), nameof(YakimaTankWeaponSync.muzzle));

            Vector3 position = prefab.transform.InverseTransformPoint(muzzle.position);
            Assert.That(Vector3.Distance(position, new Vector3(0f, 1.5f, TestWorkspace.BarrelFront)), Is.LessThan(1e-3f), "砲口の位置 " + position.ToString("F3"));
            Assert.That(muzzle.parent.name, Is.EqualTo("GunPivot"), "砲身と一緒に回る");
            Assert.That(Quaternion.Angle(muzzle.rotation, prefab.transform.rotation), Is.LessThan(0.01f));
        }

        [Test]
        public void 指定した砲口は砲口の印よりも砲身のメッシュよりも優先し指定を外して生成し直すと印の位置に戻る()
        {
            var assigned = new Vector3(0.2f, 1.6f, 3.5f);
            var marker = new Vector3(0f, 1.5f, 3f);
            GameObject model = TestWorkspace.EditModel(_workspace.CreateModel("MuzzleTank"), root =>
            {
                AddAt(root, TestWorkspace.BarrelPath, "GunMuzzle", marker);
                AddAt(root, TestWorkspace.BarrelPath, "Tip", assigned);
            });
            _settings = _workspace.CreateSettings(model, "MuzzleSettings");
            _settings.FirstTurret.muzzle = model.transform.Find(TestWorkspace.BarrelPath + "/Tip");

            AssertMuzzleAt(GenerateOrFail(), "Barrel", assigned);

            _settings.FirstTurret.muzzle = null;
            AssertMuzzleAt(GenerateOrFail(), "Barrel", marker);
        }

        [Test]
        public void メッシュも砲口の印もないボーンの砲身でも指定した砲口から撃つ()
        {
            GameObject model = TestWorkspace.EditModel(_workspace.CreateRiggedModel(), root => root.Find("Armature/TurretPivot/GunPivot/MuzzlePosition").name = "Tip");
            _settings = _workspace.CreateRiggedSettings(model);
            _settings.FirstTurret.muzzle = model.transform.Find("Armature/TurretPivot/GunPivot/Tip");

            AssertMuzzleAt(GenerateOrFail(), "GunPivot", new Vector3(0f, 1.5f, TestWorkspace.BarrelFront));
        }

        [Test]
        public void 使えない砲口を指定した設定では生成せず前の生成物も変えない()
        {
            GenerateOrFail();
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);
            _settings.FirstTurret.muzzle = _settings.FirstTurret.turret;

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Diagnostics.Any(d => d.Severity == SetupSeverity.Error && d.Field == YakimaTankSetupValidator.MuzzleField), Is.True);
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before));
        }

        private static void AddAt(Transform root, string parent, string name, Vector3 position)
        {
            Transform added = new GameObject(name).transform;
            added.SetParent(root.Find(parent), false);
            added.position = root.TransformPoint(position);
        }

        private static void AssertMuzzleAt(GameObject prefab, string barrel, Vector3 expected)
        {
            var muzzle = (Transform)Reference(Udon<YakimaTankWeaponSync>(prefab), nameof(YakimaTankWeaponSync.muzzle));
            Vector3 position = prefab.transform.InverseTransformPoint(muzzle.position);
            Assert.That(Vector3.Distance(position, expected), Is.LessThan(1e-3f), "砲口の位置 " + position.ToString("F3"));
            Assert.That(muzzle.parent.name, Is.EqualTo(barrel), "砲身と一緒に回る");
            Assert.That(Quaternion.Angle(muzzle.rotation, prefab.transform.rotation), Is.LessThan(0.01f), "車体の前を向く");
        }

        [Test]
        public void 砲塔の下にメッシュがなければ砲塔の命中用のトリガーは車体の箱の前後と左右のままモデルの上端までの箱でルートの下に置く()
        {
            _settings = _workspace.CreateRiggedSettings(_workspace.CreateRiggedModel());
            GameObject prefab = GenerateOrFail();

            var body = prefab.transform.Find(YakimaTankSetupService.CollidersName + "/" + YakimaTankSetupService.BodyColliderName).GetComponent<BoxCollider>();
            Transform upper = prefab.transform.Find(YakimaTankSetupService.TurretHitboxName);
            Assert.That(upper, Is.Not.Null, "ルートの下にない");
            var area = upper.GetComponent<BoxCollider>();
            Bounds bounds = new Bounds(area.center, area.size);
            Assert.That(bounds.min.x, Is.EqualTo(body.center.x - body.size.x * 0.5f).Within(1e-3f));
            Assert.That(bounds.max.z, Is.EqualTo(body.center.z + body.size.z * 0.5f).Within(1e-3f));
            Assert.That(bounds.min.y, Is.EqualTo(body.center.y - body.size.y * 0.5f).Within(1e-3f));
            Assert.That(bounds.max.y, Is.EqualTo(TestWorkspace.TurretTop).Within(1e-3f), "モデルの上端まで");
            Assert.That(area.isTrigger, Is.True);
        }

        [Test]
        public void 砲弾の数は寿命と装填の時間から決まり生成し直すと足し引きする()
        {
            _settings.reloadTime = 1f;
            GameObject first = GenerateOrFail();
            Assert.That(Shells(first), Is.EqualTo(4));

            _settings.reloadTime = 3f;
            GameObject second = GenerateOrFail();
            Assert.That(Shells(second), Is.EqualTo(2), "余った砲弾が残っている");
            Assert.That(second.transform.Find(YakimaTankSetupService.WeaponName + "/" + YakimaTankSetupService.ShellsName).childCount, Is.EqualTo(2));
        }

        [Test]
        public void 前の生成の名前の違う命中用のトリガーと位置の参照は生成し直すと残さない()
        {
            GenerateOrFail();
            GameObject contents = PrefabUtility.LoadPrefabContents(_settings.outputPrefabPath);
            Transform turret = contents.transform.Find(YakimaTankSetupService.ModelName + "/" + TestWorkspace.TurretPath);
            turret.Find(YakimaTankSetupService.TurretHitboxName).name = "TurretHitbox";
            turret.Find(YakimaTankSetupService.SeatAnchorName).name = "SeatAnchor";
            PrefabUtility.SaveAsPrefabAsset(contents, _settings.outputPrefabPath);
            PrefabUtility.UnloadPrefabContents(contents);

            GameObject prefab = GenerateOrFail();

            Assert.That(prefab.GetComponentsInChildren<UdonBehaviour>(true).Count(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankHitbox)), Is.EqualTo(2));
            Assert.That(Turret(prefab).Find("TurretHitbox"), Is.Null, "前の名前の命中用のトリガーが残った");
            Assert.That(Turret(prefab).Find("SeatAnchor"), Is.Null, "前の名前の位置の参照が残った");
        }

        private static int Shells(GameObject prefab)
        {
            return prefab.GetComponentsInChildren<UdonBehaviour>(true).Count(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankShell));
        }

        [Test]
        public void 前に砲塔の下に置いた座席も生成し直すとルートの下へ移り座席のオブジェクトを保つ()
        {
            GameObject first = GenerateOrFail();
            long seatId = LocalId(Udon<YakimaTankSeat>(first).gameObject);
            GameObject contents = PrefabUtility.LoadPrefabContents(_settings.outputPrefabPath);
            Transform oldSeat = contents.GetComponentsInChildren<VRC.SDK3.Components.VRCStation>(true).Single().transform;
            oldSeat.SetParent(contents.transform.Find(YakimaTankSetupService.ModelName + "/" + TestWorkspace.TurretPath), true);
            PrefabUtility.SaveAsPrefabAsset(contents, _settings.outputPrefabPath);
            PrefabUtility.UnloadPrefabContents(contents);

            GameObject second = GenerateOrFail();

            Assert.That(Udon<YakimaTankSeat>(second).transform.parent, Is.SameAs(second.transform));
            Assert.That(LocalId(Udon<YakimaTankSeat>(second).gameObject), Is.EqualTo(seatId), "座席が作り直された");
        }

        [Test]
        public void 座席はVRCStationで乗り物用に移動を止め移動の入力では降りずその場で乗り降りする()
        {
            GameObject prefab = GenerateOrFail();
            var station = prefab.GetComponentsInChildren<VRC.SDK3.Components.VRCStation>(true).Single();

            Assert.That(station.PlayerMobility, Is.EqualTo(VRC.SDKBase.VRCStation.Mobility.ImmobilizeForVehicle));
            Assert.That(station.stationEnterPlayerLocation, Is.SameAs(station.transform));
            Assert.That(station.stationExitPlayerLocation, Is.SameAs(station.transform));
            Assert.That(station.disableStationExit, Is.True, "VRCStation の標準の降り方（移動・ジャンプ）を止め、座席の Udon が降ろす");
        }

        [Test]
        public void 乗車の判定は前後と左右が車体のコライダーより5cm外で上下がモデル全体より5cm外のDefaultのトリガー()
        {
            GameObject prefab = GenerateOrFail();
            UdonBehaviour boarding = Udon<YakimaTankBoarding>(prefab);
            var area = boarding.GetComponent<BoxCollider>();

            Assert.That(area.isTrigger, Is.True);
            Assert.That(boarding.gameObject.layer, Is.EqualTo(0), "Default");
            Assert.That(Reference(boarding, nameof(YakimaTankBoarding.area)), Is.SameAs(area));
            // 車体のコライダーは x ±1・z ±2（転輪の外側 ±1.3 は含めない）。モデル全体は地面 0 から砲塔の上面 1.74。
            Assert.That(Vector3.Distance(area.center, new Vector3(0f, TestWorkspace.TurretTop * 0.5f, 0f)), Is.LessThan(1e-3f), "中心 " + area.center.ToString("F3"));
            Assert.That(Vector3.Distance(area.size, new Vector3(2.1f, TestWorkspace.TurretTop + 0.1f, 4.1f)), Is.LessThan(1e-3f), "大きさ " + area.size.ToString("F3"));
        }

        [Test]
        public void 砲身が車体の前に突き出すモデルでも乗車の判定の前端は車体のコライダーの前端より5cm前()
        {
            _settings = _workspace.CreateMeshlessParentSettings(_workspace.CreateMeshlessParentModel());
            GameObject prefab = GenerateOrFail();
            var area = Udon<YakimaTankBoarding>(prefab).GetComponent<BoxCollider>();

            Assert.That(area.center.z + area.size.z * 0.5f, Is.EqualTo(TestWorkspace.MeshlessHullFront + 0.05f).Within(1e-4f), "砲身の先 5 ではない");
        }

        [Test]
        public void 車体のコライダーとWheelColliderはWalkthroughのレイヤーに置く()
        {
            GameObject prefab = GenerateOrFail();
            int walkthrough = LayerMask.NameToLayer(YakimaTankSetupValidator.WalkthroughLayer);

            Assert.That(walkthrough, Is.GreaterThanOrEqualTo(0), "プロジェクトに Walkthrough がない（判定にならない）");
            Assert.That(prefab.transform.Find("Colliders/Body").gameObject.layer, Is.EqualTo(walkthrough));
            Assert.That(prefab.GetComponentsInChildren<WheelCollider>(true).Select(w => w.gameObject.layer), Is.All.EqualTo(walkthrough));
        }

        [Test]
        public void コライダー付きのモデルでは元のトリガーでないコライダーを生成Prefabの中で無効にし元のアセットは変えない()
        {
            GameObject withColliders = _workspace.CreateModel("ColliderTank", withColliders: true);
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(withColliders, "ColliderSettings");
            string before = TestWorkspace.Hash(AssetDatabase.GetAssetPath(withColliders));

            SetupResult result = YakimaTankSetupService.Generate(settings);
            Assert.That(result.Succeeded, Is.True, result.Error);
            Transform model = AssetDatabase.LoadAssetAtPath<GameObject>(settings.outputPrefabPath).transform.Find(YakimaTankSetupService.ModelName);

            Assert.That(model.Find("Hull").GetComponent<BoxCollider>().enabled, Is.False);
            Assert.That(model.Find(TestWorkspace.TurretPath).GetComponent<SphereCollider>().enabled, Is.True, "トリガーは無効にしない");
            Assert.That(withColliders.transform.Find("Hull").GetComponent<BoxCollider>().enabled, Is.True);
            Assert.That(TestWorkspace.Hash(AssetDatabase.GetAssetPath(withColliders)), Is.EqualTo(before));
        }

        [Test]
        public void 座席と乗車の判定と入力と車両の参照が保存したPrefabのUdonにそろう()
        {
            GameObject prefab = GenerateOrFail();
            UdonBehaviour seat = Udon<YakimaTankSeat>(prefab);
            UdonBehaviour control = Udon<YakimaTankControlState>(prefab);

            Assert.That(Reference(seat, nameof(YakimaTankSeat.station)), Is.SameAs(seat.GetComponent<VRC.SDK3.Components.VRCStation>()));
            Assert.That(Reference(seat, nameof(YakimaTankSeat.boarding)), Is.SameAs(Udon<YakimaTankBoarding>(prefab)));
            Assert.That(Reference(seat, nameof(YakimaTankSeat.vehicle)), Is.SameAs(Vehicle(prefab)));
            Assert.That(Reference(seat, nameof(YakimaTankSeat.control)), Is.SameAs(control));
            Assert.That(Reference(seat, nameof(YakimaTankSeat.desktopInput)), Is.SameAs(Udon<YakimaTankDesktopInput>(prefab)));
            Assert.That(Reference(seat, nameof(YakimaTankSeat.vrInput)), Is.SameAs(Udon<YakimaTankVRInput>(prefab)));
            Assert.That(Reference(Udon<YakimaTankBoarding>(prefab), nameof(YakimaTankBoarding.seat)), Is.SameAs(seat));
            Assert.That(Reference(Vehicle(prefab), nameof(YakimaTankVehicle.control)), Is.SameAs(control));
            Assert.That(Reference(Udon<YakimaTankDesktopInput>(prefab), nameof(YakimaTankDesktopInput.control)), Is.SameAs(control));
            Assert.That(Reference(Udon<YakimaTankVRInput>(prefab), nameof(YakimaTankVRInput.vehicleBody)), Is.SameAs(prefab.transform));
            Assert.That(Value<float>(Udon<YakimaTankVRInput>(prefab), nameof(YakimaTankVRInput.maxTwistAngle)), Is.EqualTo(_settings.maxTwistAngle));
        }

        [Test]
        public void WheelColliderの半径と位置は転輪のメッシュから求める()
        {
            GameObject prefab = GenerateOrFail();
            WheelCollider front = Value<WheelCollider[]>(Vehicle(prefab), nameof(YakimaTankVehicle.leftWheels))[2];

            Assert.That(front.radius, Is.EqualTo(TestWorkspace.WheelRadius).Within(1e-4f));
            Vector3 expected = YakimaTankSetupMath.WheelColliderPosition(new Vector3(-1.15f, TestWorkspace.WheelRadius, 1.2f), _settings.suspensionDistance, YakimaTankSetupService.WheelTargetPosition);
            Assert.That(Vector3.Distance(front.transform.position, expected), Is.LessThan(1e-4f));
        }

        [Test]
        public void 元のモデルのルートの回転を保ったまま向きの補正を上から掛ける()
        {
            Quaternion own = Quaternion.Euler(0f, 30f, 0f);
            GameObject rotated = _workspace.CreateModel("RotatedTank", own);
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(rotated, "RotatedSettings");
            settings.modelRotation = new Vector3(0f, 90f, 0f);

            SetupResult result = YakimaTankSetupService.Generate(settings);
            Assert.That(result.Succeeded, Is.True, result.Error);
            Transform model = AssetDatabase.LoadAssetAtPath<GameObject>(settings.outputPrefabPath).transform.Find(YakimaTankSetupService.ModelName);

            Assert.That(Quaternion.Angle(model.localRotation, Quaternion.Euler(0f, 90f, 0f) * own), Is.LessThan(0.01f));
        }

        [Test]
        public void 車体のコライダーは車体自身のメッシュから作り子の砲塔を含めない()
        {
            GameObject prefab = GenerateOrFail();
            Bounds box = new Bounds(prefab.transform.Find("Colliders/Body").GetComponent<BoxCollider>().center, prefab.transform.Find("Colliders/Body").GetComponent<BoxCollider>().size);

            Assert.That(box.max.y, Is.EqualTo(1.3f).Within(1e-4f), "車体の上端（砲塔の上端 1.54 ではない）");
            Assert.That(box.min.y, Is.EqualTo(0.5f).Within(1e-4f), "車体の下端（転輪の中心 0.4 より上）");
        }

        [Test]
        public void 車体自身にメッシュがなければ車体のコライダーは子のメッシュから砲塔と砲身を除いて作る()
        {
            _settings = _workspace.CreateMeshlessParentSettings(_workspace.CreateMeshlessParentModel());
            GameObject prefab = GenerateOrFail();
            BoxCollider collider = prefab.transform.Find("Colliders/Body").GetComponent<BoxCollider>();
            Bounds box = new Bounds(collider.center, collider.size);

            Assert.That(box.max.z, Is.EqualTo(TestWorkspace.MeshlessHullFront).Within(1e-4f), "前端が車体のメッシュの前端（砲身の先 5 ではない）");
            Assert.That(box.max.y, Is.EqualTo(TestWorkspace.MeshlessHullTop).Within(1e-4f), "上端が車体のメッシュの上端（砲塔の上端 1.7 ではない）");
        }

        [Test]
        public void 砲塔自身にメッシュがなければ座席の自動の位置は砲身を除いた砲塔のメッシュの上面の中央()
        {
            _settings = _workspace.CreateMeshlessParentSettings(_workspace.CreateMeshlessParentModel());
            GameObject prefab = GenerateOrFail();
            Transform seat = Udon<YakimaTankSeat>(prefab).transform;

            Vector3 position = prefab.transform.InverseTransformPoint(seat.position);
            Assert.That(Vector3.Distance(position, TestWorkspace.MeshlessTurretTop), Is.LessThan(1e-3f), "座席の位置 " + position.ToString("F3"));
        }

        [Test]
        public void 生成しても元のモデルのアセットは変わらない()
        {
            string before = TestWorkspace.Hash(AssetDatabase.GetAssetPath(_model));
            GenerateOrFail();
            GenerateOrFail();
            Assert.That(TestWorkspace.Hash(AssetDatabase.GetAssetPath(_model)), Is.EqualTo(before));
        }

        [Test]
        public void 二回生成してもコンポーネントとオブジェクトが重ならない()
        {
            GenerateOrFail();
            SetupResult second = YakimaTankSetupService.Generate(_settings);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);

            Assert.That(second.Succeeded, Is.True, second.Error);
            Assert.That(second.Created, Is.Empty, "2 回目に新しく作ったもの");
            Assert.That(prefab.GetComponentsInChildren<Rigidbody>(true), Has.Length.EqualTo(1));
            Assert.That(prefab.GetComponentsInChildren<WheelCollider>(true), Has.Length.EqualTo(6));
            Assert.That(prefab.GetComponentsInChildren<UdonBehaviour>(true).Select(UdonSharpEditorUtility.GetUdonSharpBehaviourType),
                Is.EquivalentTo(new[]
                {
                    typeof(YakimaTankVehicle), typeof(YakimaTankVehicleSync), typeof(YakimaTankControlState), typeof(YakimaTankDesktopInput),
                    typeof(YakimaTankVRInput), typeof(YakimaTankBoarding), typeof(YakimaTankSeat), typeof(YakimaTankWeaponSync),
                    typeof(YakimaTankHitbox), typeof(YakimaTankHitbox), typeof(YakimaTankLife), typeof(YakimaTankVehicleEffects)
                }.Concat(Enumerable.Repeat(typeof(YakimaTankShell), YakimaTankSetupMath.ShellCount(_settings.shellLifetime, _settings.reloadTime)))));
            Assert.That(prefab.GetComponentsInChildren<VRC.SDK3.Components.VRCStation>(true), Has.Length.EqualTo(1));
            Assert.That(prefab.transform.Cast<Transform>().Count(t => PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)), Is.EqualTo(1));
        }

        [Test]
        public void 生成し直してもGUIDと中のオブジェクトを保つ()
        {
            GameObject first = GenerateOrFail();
            string guid = AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath);
            long wheel = LocalId(Value<WheelCollider[]>(Vehicle(first), nameof(YakimaTankVehicle.rightWheels))[0]);
            long box = LocalId(first.transform.Find("Colliders/Body").GetComponent<BoxCollider>());
            long udon = LocalId(Vehicle(first));
            long seat = LocalId(Udon<YakimaTankSeat>(first).gameObject);
            long boarding = LocalId(Udon<YakimaTankBoarding>(first));
            long control = LocalId(Udon<YakimaTankControlState>(first));
            long sync = LocalId(Udon<YakimaTankVehicleSync>(first));

            _settings.mass = 1234f;
            _settings.suspensionDistance = 0.3f;
            GameObject second = GenerateOrFail();

            Assert.That(AssetDatabase.AssetPathToGUID(_settings.outputPrefabPath), Is.EqualTo(guid));
            Assert.That(LocalId(Value<WheelCollider[]>(Vehicle(second), nameof(YakimaTankVehicle.rightWheels))[0]), Is.EqualTo(wheel));
            Assert.That(LocalId(second.transform.Find("Colliders/Body").GetComponent<BoxCollider>()), Is.EqualTo(box));
            Assert.That(LocalId(Vehicle(second)), Is.EqualTo(udon));
            Assert.That(LocalId(Udon<YakimaTankSeat>(second).gameObject), Is.EqualTo(seat), "座席");
            Assert.That(LocalId(Udon<YakimaTankBoarding>(second)), Is.EqualTo(boarding), "乗車の判定");
            Assert.That(LocalId(Udon<YakimaTankControlState>(second)), Is.EqualTo(control), "共通操作値");
            Assert.That(LocalId(Udon<YakimaTankVehicleSync>(second)), Is.EqualTo(sync), "同期");
            Assert.That(second.GetComponentsInChildren<UdonBehaviour>(true).Count(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankVehicleSync)), Is.EqualTo(1), "同期の Udon が重なった");
            Assert.That(Value<float>(Vehicle(second), nameof(YakimaTankVehicle.mass)), Is.EqualTo(1234f));
        }

        [Test]
        public void 生成し直してもシーンのインスタンスへの参照と手の値が保たれる()
        {
            GameObject prefab = GenerateOrFail();
            Scene scene = TestWorkspace.OpenEmptyScene();
            try
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                WheelCollider wheel = instance.GetComponentsInChildren<WheelCollider>(true).Single(w => w.name == "L1");
                var holder = new GameObject("Holder");
                SceneManager.MoveGameObjectToScene(holder, scene);
                var constraint = holder.AddComponent<LookAtConstraint>();
                constraint.AddSource(new ConstraintSource { sourceTransform = wheel.transform, weight = 1f });
                Light light = instance.AddComponent<Light>();
                light.intensity = 3f;

                _settings.driveTorque = 999f;
                GenerateOrFail();

                Assert.That(instance != null, Is.True, "インスタンスが消えた");
                Assert.That(constraint.GetSource(0).sourceTransform, Is.SameAs(wheel.transform), "シーンからの参照が切れた");
                Assert.That(wheel != null && wheel.name == "L1", Is.True);
                Assert.That(instance.GetComponent<Light>().intensity, Is.EqualTo(3f), "インスタンスに足した値が消えた");
                Assert.That(Value<float>(Vehicle(prefab), nameof(YakimaTankVehicle.driveTorque)), Is.EqualTo(999f));
            }
            finally
            {
                TestWorkspace.OpenEmptyScene();
            }
        }

        [Test]
        public void 保存の前に失敗したら前の成果物はそのまま残る()
        {
            GenerateOrFail();
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);
            string controllerBefore = TestWorkspace.Hash(TrackControllerPath);
            YakimaTankSetupService.BeforeSaveForTests = _ => throw new InvalidOperationException("テストの失敗");
            _settings.mass = 1f;

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before));
            Assert.That(TestWorkspace.Hash(TrackControllerPath), Is.EqualTo(controllerBefore), "Prefab より先に保存する履帯の表示用の Controller も前の中身");
        }

        [Test]
        public void 保存の後の検査で失敗したら控えから前の成果物に戻す()
        {
            GenerateOrFail();
            string before = TestWorkspace.Hash(_settings.outputPrefabPath);
            YakimaTankSetupService.AfterSaveForTests = _ => throw new InvalidOperationException("テストの失敗");
            _settings.mass = 1f;

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.RestoredPrevious, Is.True);
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(before));
        }

        // ---- リファクタ第一段階 1B 特性テスト（RF-03・RF-04） ----

        private string[] MaterialPaths()
        {
            string folder = Path.GetDirectoryName(_settings.outputPrefabPath).Replace(Path.DirectorySeparatorChar, '/');
            return new[]
            {
                folder + "/" + YakimaTankSetupService.ShellMaterialName,
                folder + "/" + YakimaTankSetupService.HealthBackMaterialName,
                folder + "/" + YakimaTankSetupService.HealthFillMaterialName,
            };
        }

        // 記録のうち、出力先フォルダの部分だけを共通の表記に置き換える。
        // フォルダより後ろ（ファイル名など）はそのまま残すので、本当の差異は見える。
        private static string[] NormalizeOutputFolder(IEnumerable<string> records, string outputPrefabPath)
        {
            string folder = Path.GetDirectoryName(outputPrefabPath).Replace(Path.DirectorySeparatorChar, '/');
            return records
                .Select(record => record.StartsWith(folder + "/", StringComparison.Ordinal)
                    ? "<出力先>/" + record.Substring(folder.Length + 1)
                    : record)
                .ToArray();
        }

        [Test]
        public void 画面経由と直接生成で構成と診断とUdonの結線が一致し繰り返しても重ならない()
        {
            YakimaTankSetupSettingsV0_8 screenSettings = _workspace.CreateSettings(_model, "ScreenSettings");
            screenSettings.outputPrefabPath = _workspace.Folder + "/GeneratedScreen/Vehicle.prefab";

            SetupResult direct = YakimaTankSetupService.Generate(_settings);
            Assert.That(direct.Succeeded, Is.True, direct.Error);
            SetupResult screen = YakimaTankTrackClipSetup.GenerateVehicle(screenSettings, null, null, out _, root: _workspace.Folder);
            Assert.That(screen.Succeeded, Is.True, screen.Error);

            Assert.That(
                screen.Diagnostics.Select(d => d.Severity + ":" + d.Field + ":" + d.Message),
                Is.EqualTo(direct.Diagnostics.Select(d => d.Severity + ":" + d.Field + ":" + d.Message)),
                "診断が経路で違う");
            // 出力先フォルダだけが経路で違う（Generated と GeneratedScreen）ので、その部分だけを
            // 揃えて比べる。ファイル名・種類・数の違いは隠れない。
            Assert.That(
                NormalizeOutputFolder(screen.Created, screenSettings.outputPrefabPath),
                Is.EqualTo(NormalizeOutputFolder(direct.Created, _settings.outputPrefabPath)),
                "作ったものの記録が経路で違う");
            Assert.That(
                NormalizeOutputFolder(screen.Removed, screenSettings.outputPrefabPath),
                Is.EqualTo(NormalizeOutputFolder(direct.Removed, _settings.outputPrefabPath)),
                "消したものの記録が経路で違う");

            GameObject directPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            GameObject screenPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(screenSettings.outputPrefabPath);
            string[] directShape = Describe(directPrefab);
            Assert.That(Describe(screenPrefab), Is.EqualTo(directShape), "構成・部品・Udon の結線先が経路で違う");

            // 繰り返しても重ならず、形も変わらない。
            Assert.That(YakimaTankSetupService.Generate(_settings).Succeeded, Is.True);
            Assert.That(YakimaTankTrackClipSetup.GenerateVehicle(screenSettings, null, null, out _, root: _workspace.Folder).Succeeded, Is.True);
            Assert.That(Describe(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath)), Is.EqualTo(directShape), "直接生成を繰り返すと形が変わる");
            Assert.That(Describe(AssetDatabase.LoadAssetAtPath<GameObject>(screenSettings.outputPrefabPath)), Is.EqualTo(directShape), "画面経由を繰り返すと形が変わる");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void 初めての生成に失敗したら作った材質とControllerとPrefabを残さない(bool afterSave)
        {
            if (afterSave)
            {
                YakimaTankSetupService.AfterSaveForTests = _ => throw new InvalidOperationException("テストの失敗");
            }
            else
            {
                YakimaTankSetupService.BeforeSaveForTests = _ => throw new InvalidOperationException("テストの失敗");
            }

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), Is.Null, "Prefab が残る");
            Assert.That(AssetDatabase.LoadMainAssetAtPath(TrackControllerPath), Is.Null, "Controller が残る");
            foreach (string materialPath in MaterialPaths())
            {
                Assert.That(AssetDatabase.LoadMainAssetAtPath(materialPath), Is.Null, "材質が残る: " + materialPath);
                Assert.That(File.Exists(Path.GetFullPath(materialPath)), Is.False, "材質のファイルが残る: " + materialPath);
            }
        }

        [Test]
        public void 生成に失敗しても前からある材質は消さない()
        {
            AssetDatabase.CreateFolder(_workspace.Folder, "Generated");
            var colors = new Dictionary<string, Color>();
            foreach (string materialPath in MaterialPaths())
            {
                var material = new Material(Shader.Find("Unlit/Color")) { color = Color.magenta };
                AssetDatabase.CreateAsset(material, materialPath);
                colors[materialPath] = material.color;
            }

            YakimaTankSetupService.BeforeSaveForTests = _ => throw new InvalidOperationException("テストの失敗");
            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            foreach (string materialPath in MaterialPaths())
            {
                Material kept = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
                Assert.That(kept, Is.Not.Null, "前からある材質が消えた: " + materialPath);
                Assert.That(kept.color, Is.EqualTo(colors[materialPath]), "利用者の色が変わった: " + materialPath);
            }
        }

        [Test]
        public void Prefabの復元に失敗したら成功扱いにせず対象をエラーに含める()
        {
            GenerateOrFail();
            string controllerBefore = TestWorkspace.Hash(TrackControllerPath);
            YakimaTankSetupService.AfterSaveForTests = _ => throw new InvalidOperationException("テストの失敗");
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
            Assert.That(result.RestoredPrevious, Is.False, "部分復元を戻せたことにしている");
            Assert.That(result.Error, Does.Contain("テストの失敗").And.Contain("復元にも失敗").And.Contain(_settings.outputPrefabPath),
                "どの対象の復元に失敗したか分からない");
            Assert.That(TestWorkspace.Hash(TrackControllerPath), Is.EqualTo(controllerBefore), "Prefab の復元失敗で Controller の復元まで止まる");
        }

        [Test]
        public void Controllerの復元に失敗したら成功扱いにせず対象をエラーに含める()
        {
            GenerateOrFail();
            string prefabBefore = TestWorkspace.Hash(_settings.outputPrefabPath);
            YakimaTankSetupService.BeforeSaveForTests = _ => throw new InvalidOperationException("テストの失敗");
            YakimaTankSetupService.BeforeRestoreForTests = targetPath =>
            {
                if (targetPath == TrackControllerPath)
                {
                    throw new InvalidOperationException("復元のテストの失敗");
                }
            };

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.RestoredPrevious, Is.False, "復元失敗を戻せたことにしている");
            Assert.That(result.Error, Does.Contain("テストの失敗").And.Contain("復元にも失敗").And.Contain(TrackControllerPath),
                "どの対象の復元に失敗したか分からない");
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(prefabBefore), "保存前の失敗で Prefab が変わる");
        }

        [UnityTest]
        public IEnumerator 初めての生成の成功時と失敗時でプレビューシーンと一時オブジェクトを残さない()
        {
            Scene scene = TestWorkspace.OpenEmptyScene();
            try
            {
                Assert.That(EditorSceneManager.SaveScene(scene, _workspace.Folder + "/Open.unity"), Is.True);
                int previewBefore = EditorSceneManager.previewSceneCount;
                int rootsBefore = scene.rootCount;

                GenerateOrFail();
                yield return TestWorkspace.WaitForDelayCalls();
                Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previewBefore), "成功時にプレビューシーンが残る");
                Assert.That(scene.rootCount, Is.EqualTo(rootsBefore), "成功時に開いているシーンへ一時オブジェクトが残る");
                Assert.That(scene.isDirty, Is.False, "成功時に開いているシーンが未保存になる");

                YakimaTankSetupSettingsV0_8 failing = _workspace.CreateSettings(_model, "FailingSettings");
                failing.outputPrefabPath = _workspace.Folder + "/GeneratedFailing/Vehicle.prefab";
                YakimaTankSetupService.BeforeSaveForTests = _ => throw new InvalidOperationException("テストの失敗");
                SetupResult result = YakimaTankSetupService.Generate(failing);
                Assert.That(result.Succeeded, Is.False);
                yield return TestWorkspace.WaitForDelayCalls();
                Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previewBefore), "失敗時にプレビューシーンが残る");
                Assert.That(scene.rootCount, Is.EqualTo(rootsBefore), "失敗時に開いているシーンへ一時オブジェクトが残る");
                Assert.That(scene.isDirty, Is.False, "失敗時に開いているシーンが未保存になる");
            }
            finally
            {
                TestWorkspace.OpenEmptyScene();
            }
        }

        [Test]
        public void 検証にErrorがあれば何も作らない()
        {
            _settings.body = null;
            SetupResult result = YakimaTankSetupService.Generate(_settings);
            Assert.That(result.Succeeded, Is.False);
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), Is.Null);
        }

        [Test]
        public void 作業値を設定に保存してから生成し直すと値が再現する()
        {
            GenerateOrFail();
            YakimaTankSetupSettingsV0_8 working = Object.Instantiate(_settings);
            try
            {
                working.maxTurnRate = 45f;
                working.centerOfMassOffset = new Vector3(0f, -0.3f, 0f);
                working.seatOffset = new Vector3(0f, 0.2f, 0f);
                working.maxTwistAngle = 30f;
                working.sendInterval = 0.2f;
                working.maxExtrapolation = 0.5f;
                working.contactMaxPushAcceleration = 3f;
                Assert.That(_settings.maxTurnRate, Is.Not.EqualTo(45f), "保存する前に設定が変わっている");
                Assert.That(_settings.seatOffset, Is.Not.EqualTo(working.seatOffset), "保存する前に座席のずらしが変わっている");

                YakimaTankPlayTuning.SaveWorkingValues(working, _settings);
                GameObject prefab = GenerateOrFail();

                Assert.That(Value<float>(Vehicle(prefab), nameof(YakimaTankVehicle.maxTurnRate)), Is.EqualTo(45f));
                Assert.That(Value<Vector3>(Vehicle(prefab), nameof(YakimaTankVehicle.centerOfMassOffset)), Is.EqualTo(new Vector3(0f, -0.3f, 0f)));
                Assert.That(Value<Vector3>(Udon<YakimaTankSeat>(prefab), nameof(YakimaTankSeat.seatOffset)), Is.EqualTo(new Vector3(0f, 0.2f, 0f)));
                Assert.That(Value<float>(Udon<YakimaTankVRInput>(prefab), nameof(YakimaTankVRInput.maxTwistAngle)), Is.EqualTo(30f));
                Assert.That(Value<float>(Udon<YakimaTankVehicleSync>(prefab), nameof(YakimaTankVehicleSync.sendInterval)), Is.EqualTo(0.2f));
                Assert.That(Value<float>(Udon<YakimaTankVehicleSync>(prefab), nameof(YakimaTankVehicleSync.maxExtrapolation)), Is.EqualTo(0.5f));
                Assert.That(Value<float>(Udon<YakimaTankVehicleSync>(prefab), nameof(YakimaTankVehicleSync.contactMaxPushAcceleration)), Is.EqualTo(3f));
            }
            finally
            {
                Object.DestroyImmediate(working);
            }
        }

        [Test]
        public void 同じ設定の作業値は作り直さずに変えた値を保つ()
        {
            var working = new YakimaTankWorkingValues();
            try
            {
                working.For(_settings).maxTurnRate = 45f;

                Assert.That(working.For(_settings).maxTurnRate, Is.EqualTo(45f));
            }
            finally
            {
                working.Discard();
            }
        }

        [Test]
        public void 設定を替えると作業値は新しい設定から作り直し前の設定の値で上書きしない()
        {
            YakimaTankSetupSettingsV0_8 other = _workspace.CreateSettings(_model, "OtherSettings");
            other.maxTurnRate = 20f;
            var working = new YakimaTankWorkingValues();
            try
            {
                working.For(_settings).maxTurnRate = 45f;

                YakimaTankSetupSettingsV0_8 forOther = working.For(other);
                YakimaTankPlayTuning.SaveWorkingValues(forOther, other);

                Assert.That(forOther.maxTurnRate, Is.EqualTo(20f));
                Assert.That(other.maxTurnRate, Is.EqualTo(20f));
                Assert.That(_settings.maxTurnRate, Is.Not.EqualTo(45f), "保存していない作業値が元の設定に入っている");
            }
            finally
            {
                working.Discard();
            }
        }

        [Test]
        public void 元のモデルを差し替えると入れ子のモデルだけを置き換えて転輪は使い回す()
        {
            GameObject first = GenerateOrFail();
            long wheel = LocalId(Value<WheelCollider[]>(Vehicle(first), nameof(YakimaTankVehicle.leftWheels))[0]);
            long seat = LocalId(Udon<YakimaTankSeat>(first).gameObject);
            GameObject other = _workspace.CreateModel("OtherTank");
            YakimaTankSetupSettingsV0_8 otherSettings = _workspace.CreateSettings(other, "OtherSettings");
            YakimaTankRuntimeValues.Copy(_settings, otherSettings);
            _settings.modelPrefab = other;
            _settings.body = otherSettings.body;
            _settings.leftWheels = otherSettings.leftWheels;
            _settings.rightWheels = otherSettings.rightWheels;
            _settings.turrets = TestWorkspace.Turret(otherSettings.FirstTurret.turret, otherSettings.FirstTurret.barrel);

            GameObject second = GenerateOrFail();

            Transform model = second.transform.Find(YakimaTankSetupService.ModelName);
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(model.gameObject), Is.SameAs(other));
            Assert.That(second.transform.Cast<Transform>().Count(t => PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)), Is.EqualTo(1));
            Assert.That(LocalId(Value<WheelCollider[]>(Vehicle(second), nameof(YakimaTankVehicle.leftWheels))[0]), Is.EqualTo(wheel));
            Assert.That(LocalId(Udon<YakimaTankSeat>(second).gameObject), Is.EqualTo(seat), "座席が作り直された");
            Assert.That(Udon<YakimaTankSeat>(second).transform.parent, Is.SameAs(second.transform), "座席がルートの下でない");
            var anchor = (Transform)Reference(Udon<YakimaTankSeat>(second), nameof(YakimaTankSeat.seatAnchor));
            Assert.That(anchor.parent, Is.SameAs(model.Find(TestWorkspace.TurretPath)), "位置の参照が新しいモデルの砲塔の下でない");
        }

        // ---- 走行の演出の生成（基本演出 SPEC の FX-GEN-01・FX-WHL-01・FX-TUN-01、TASKS の T5） ----

        [Test]
        public void 走行の演出のUdonは新しく作っても作り直してもルートの子のEffectsに1つで同期せずルートと車体の同期と生存の状態を指す()
        {
            long first = 0;
            foreach (string pass in new[] { "新しく作る", "作り直す" })
            {
                GameObject prefab = GenerateOrFail();
                UdonBehaviour[] all = prefab.GetComponentsInChildren<UdonBehaviour>(true)
                    .Where(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankVehicleEffects))
                    .ToArray();

                Assert.That(all, Has.Length.EqualTo(1), pass);
                UdonBehaviour effects = all[0];
                Assert.That(effects.transform.parent, Is.SameAs(prefab.transform), pass);
                Assert.That(effects.name, Is.EqualTo(YakimaTankSetupService.EffectsName), pass);
                Assert.That(effects.GetComponents<UdonBehaviour>(), Has.Length.EqualTo(1), pass + "：同じ GameObject にほかの Udon がない（同期の方式が混ざらない）");
                Assert.That(effects.SyncMethod, Is.EqualTo(VRC.SDKBase.Networking.SyncType.None), pass);
                Assert.That(Reference(effects, nameof(YakimaTankVehicleEffects.root)), Is.SameAs(prefab.transform), pass);
                Assert.That(Reference(effects, nameof(YakimaTankVehicleEffects.vehicleSync)), Is.SameAs(Udon<YakimaTankVehicleSync>(prefab)), pass);
                Assert.That(Reference(effects, nameof(YakimaTankVehicleEffects.life)), Is.SameAs(Udon<YakimaTankLife>(prefab)), pass);
                if (first == 0)
                {
                    first = LocalId(effects.gameObject);
                }
                else
                {
                    Assert.That(LocalId(effects.gameObject), Is.EqualTo(first), "作り直すと Effects のオブジェクトが替わった");
                }
            }
        }

        [Test]
        public void 走行の演出の転輪は左右で数と半径が違っても設定と同じ順に生成したモデルの中の輪を指しWheelColliderと同じ半径を持つ()
        {
            GameObject model = TestWorkspace.EditModel(_workspace.CreateModel("MixedWheels"),
                root => TestWorkspace.ResizeWheel(root.Find("Right").GetChild(1), 0.5f));
            _settings = _workspace.CreateSettings(model, "MixedSettings");
            _settings.leftWheels = _settings.leftWheels.Reverse().ToArray();
            _settings.rightWheels = _settings.rightWheels.Take(2).ToArray();
            GameObject prefab = GenerateOrFail();
            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
            Transform modelInstance = prefab.transform.Find(YakimaTankSetupService.ModelName);
            string modelPath = AssetDatabase.GetAssetPath(model);

            void AssertSide(string side, string wheelsName, string radiiName, Transform[] mapped, string collidersName)
            {
                Transform[] shown = Value<Transform[]>(effects, wheelsName);
                float[] radii = Value<float[]>(effects, radiiName);
                WheelCollider[] colliders = Value<WheelCollider[]>(Vehicle(prefab), collidersName);
                Assert.That(shown, Has.Length.EqualTo(mapped.Length), side);
                Assert.That(radii, Has.Length.EqualTo(mapped.Length), side);
                for (int index = 0; index < mapped.Length; index++)
                {
                    Assert.That(shown[index].IsChildOf(modelInstance), Is.True, $"{side} {index}：生成したモデルの中");
                    Assert.That(PrefabUtility.GetCorrespondingObjectFromSourceAtPath(shown[index], modelPath), Is.SameAs(mapped[index]), $"{side} {index}：設定と同じ順");
                    Assert.That(shown[index].GetComponent<WheelCollider>() == null, Is.True, $"{side} {index}：WheelCollider とは別の Transform");
                    Assert.That(shown[index], Is.Not.SameAs(colliders[index].transform), $"{side} {index}");
                    Assert.That(radii[index], Is.EqualTo(colliders[index].radius).Within(1e-5f), $"{side} {index}：同じ番号の WheelCollider と同じ半径");
                }
            }

            AssertSide("左", nameof(YakimaTankVehicleEffects.leftRoadWheels), nameof(YakimaTankVehicleEffects.leftRoadWheelRadii), _settings.leftWheels, nameof(YakimaTankVehicle.leftWheels));
            AssertSide("右", nameof(YakimaTankVehicleEffects.rightRoadWheels), nameof(YakimaTankVehicleEffects.rightRoadWheelRadii), _settings.rightWheels, nameof(YakimaTankVehicle.rightWheels));
            Assert.That(Value<float[]>(effects, nameof(YakimaTankVehicleEffects.rightRoadWheelRadii)), Is.EqualTo(new[] { TestWorkspace.WheelRadius, 0.5f }).Within(1e-4f),
                "右は大きさの違う 2 つ（判定にならない）");
        }

        [Test]
        public void 回すだけの輪を足しても左右の履帯の中心の間隔の半分は転輪だけから求めた値のままで回すだけの輪にWheelColliderを作らない()
        {
            // 回すだけの輪を転輪より内側へ寄せ、左右で数も変える。b に入れてしまうと値が変わる置き方にする（入れると 0.949 になる）。
            GameObject model = TestWorkspace.EditModel(_workspace.CreateModel("ExtraWheels", withEffectParts: true), root =>
            {
                foreach (Transform wheel in TestWorkspace.Children(root.Find("LeftExtra")))
                {
                    wheel.localPosition = new Vector3(-0.3f, wheel.localPosition.y, wheel.localPosition.z);
                }

                foreach (Transform wheel in TestWorkspace.Children(root.Find("RightExtra")))
                {
                    wheel.localPosition = new Vector3(0.9f, wheel.localPosition.y, wheel.localPosition.z);
                }
            });
            _settings = _workspace.CreateSettings(model, "ExtraSettings");
            float without = Value<float>(Udon<YakimaTankVehicleEffects>(GenerateOrFail()), nameof(YakimaTankVehicleEffects.halfTrackWidth));
            Assert.That(without, Is.EqualTo(1.15f).Within(1e-4f), "転輪の中心の x は左右 ±1.15");

            _settings.leftExtraWheels = TestWorkspace.Children(model.transform.Find("LeftExtra"));
            _settings.rightExtraWheels = TestWorkspace.Children(model.transform.Find("RightExtra"));
            GameObject prefab = GenerateOrFail();
            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);

            Transform[] leftExtra = Value<Transform[]>(effects, nameof(YakimaTankVehicleEffects.leftExtraWheels));
            Transform[] rightExtra = Value<Transform[]>(effects, nameof(YakimaTankVehicleEffects.rightExtraWheels));
            Assert.That(leftExtra, Has.Length.EqualTo(2), "回すだけの輪を渡していない（判定にならない）");
            Assert.That(rightExtra, Has.Length.EqualTo(1), "回すだけの輪を渡していない（判定にならない）");
            Assert.That(Value<float>(effects, nameof(YakimaTankVehicleEffects.halfTrackWidth)), Is.EqualTo(without).Within(1e-6f));
            Assert.That(prefab.GetComponentsInChildren<WheelCollider>(true), Has.Length.EqualTo(6), "WheelCollider は転輪の数のまま");
            Assert.That(Value<WheelCollider[]>(Vehicle(prefab), nameof(YakimaTankVehicle.leftWheels)), Has.Length.EqualTo(3));
            Assert.That(Value<WheelCollider[]>(Vehicle(prefab), nameof(YakimaTankVehicle.rightWheels)), Has.Length.EqualTo(3));
            Assert.That(leftExtra.Concat(rightExtra).All(w => w.GetComponentInChildren<WheelCollider>(true) == null), Is.True, "回すだけの輪に WheelCollider がない");
        }

        [Test]
        public void 回すだけの輪は設定と同じ順に生成したモデルの中の輪を指し半径は手動の半径を使わずその輪のメッシュから求めメッシュがなければ0にする()
        {
            GameObject model = TestWorkspace.EditModel(_workspace.CreateModel("ExtraRadius", withEffectParts: true), root =>
            {
                TestWorkspace.ResizeWheel(root.Find("LeftExtra").GetChild(1), 0.3f);
                new GameObject("Marker").transform.SetParent(root.Find("RightExtra"), false);
            });
            _settings = _workspace.CreateSettings(model, "ExtraRadiusSettings");
            _settings.wheelRadius = 0.45f;
            Transform[] leftMapped = TestWorkspace.Children(model.transform.Find("LeftExtra")).Reverse().ToArray();
            Transform[] rightMapped = TestWorkspace.Children(model.transform.Find("RightExtra"));
            Assert.That(rightMapped.Last().name, Is.EqualTo("Marker"), "前提：右の 2 つ目はメッシュのない輪");
            _settings.leftExtraWheels = leftMapped;
            _settings.rightExtraWheels = rightMapped;
            GameObject prefab = GenerateOrFail();
            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
            Transform modelInstance = prefab.transform.Find(YakimaTankSetupService.ModelName);
            string modelPath = AssetDatabase.GetAssetPath(model);

            Transform[] leftShown = Value<Transform[]>(effects, nameof(YakimaTankVehicleEffects.leftExtraWheels));
            Assert.That(leftShown.Select(w => w.IsChildOf(modelInstance)), Is.All.True, "生成したモデルの中");
            Assert.That(leftShown.Select(w => PrefabUtility.GetCorrespondingObjectFromSourceAtPath(w, modelPath)), Is.EqualTo(leftMapped), "設定と同じ順");
            Assert.That(Value<float[]>(effects, nameof(YakimaTankVehicleEffects.leftRoadWheelRadii)), Is.All.EqualTo(0.45f).Within(1e-5f), "転輪は手動の半径");
            Assert.That(Value<float[]>(effects, nameof(YakimaTankVehicleEffects.leftExtraWheelRadii)), Is.EqualTo(new[] { 0.3f, TestWorkspace.WheelRadius }).Within(1e-4f));
            Assert.That(Value<float[]>(effects, nameof(YakimaTankVehicleEffects.rightExtraWheelRadii)), Is.EqualTo(new[] { TestWorkspace.WheelRadius, 0f }).Within(1e-4f),
                "メッシュのない輪は 0（演出の Udon がその輪だけを回さない）");
        }

        // ---- エンジン音の生成（基本演出 SPEC の FX-ENG-01・FX-OPT-01、TASKS の T6） ----

        [Test]
        public void エンジンの音源は素材がなくてもEffectsの子に1本だけ車体の中心に置きループして自動で鳴らさず3Dで設定のクリップを持つ()
        {
            AudioClip clip = _workspace.CreateAudioClip("Engine");
            long first = 0;
            foreach ((string pass, AudioClip expected) in new[] { ("素材なし", (AudioClip)null), ("素材あり", clip), ("素材を外して作り直す", (AudioClip)null) })
            {
                _settings.engineLoopClip = expected;
                GameObject prefab = GenerateOrFail();
                AudioSource[] sources = prefab.GetComponentsInChildren<AudioSource>(true);
                Assert.That(sources, Has.Length.EqualTo(1), pass + "：音源は車両に 1 本");
                AudioSource source = sources[0];
                UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
                Assert.That(Reference(effects, nameof(YakimaTankVehicleEffects.engineSource)), Is.SameAs(source), pass + "：演出の Udon が音源を指す");
                Assert.That(source.transform.parent, Is.SameAs(effects.transform), pass);
                Assert.That(source.name, Is.EqualTo(YakimaTankSetupService.EngineSoundName), pass);
                var body = prefab.transform.Find(YakimaTankSetupService.CollidersName + "/" + YakimaTankSetupService.BodyColliderName).GetComponent<BoxCollider>();
                Assert.That(Vector3.Distance(source.transform.position, body.transform.TransformPoint(body.center)), Is.LessThan(1e-4f), pass + "：車体のコライダーの中心");
                Assert.That(source.clip, Is.SameAs(expected), pass);
                Assert.That(source.loop, Is.True, pass);
                Assert.That(source.playOnAwake, Is.False, pass);
                Assert.That(source.spatialBlend, Is.EqualTo(1f), pass);
                if (first == 0)
                {
                    first = LocalId(source);
                }
                else
                {
                    Assert.That(LocalId(source), Is.EqualTo(first), pass + "：作り直すと音源が替わった");
                }
            }
        }

        [Test]
        public void 走行の演出のUdonに再適用できる13項目の設定の値が入る()
        {
            _settings.animateRoadWheels = true;
            _settings.leftWheelAxis = new Vector3(0f, 1f, 0f);
            _settings.rightWheelAxis = new Vector3(0f, 0f, 1f);
            _settings.invertLeftWheels = true;
            _settings.invertRightWheels = true;
            _settings.engineFullLoadSpeed = 5f;
            _settings.engineIdlePitch = 0.7f;
            _settings.engineFullPitch = 1.6f;
            _settings.engineIdleVolume = 0.3f;
            _settings.engineFullVolume = 0.9f;
            _settings.engineResponseSeconds = 0.4f;
            _settings.leftTrackCycleMeters = 1.5f;
            _settings.rightTrackCycleMeters = 2.5f;
            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(GenerateOrFail());
            var defaults = ScriptableObject.CreateInstance<YakimaTankSetupSettingsV0_8>();
            try
            {
                Assert.That(YakimaTankRuntimeValues.EffectsNames.Count, Is.EqualTo(13));
                foreach (string name in YakimaTankRuntimeValues.EffectsNames)
                {
                    object expected = YakimaTankRuntimeValues.SettingsField(name).GetValue(_settings);
                    Assert.That(expected, Is.Not.EqualTo(YakimaTankRuntimeValues.SettingsField(name).GetValue(defaults)), name + " を既定値と違う値にしていない（判定にならない）");
                    Assert.That(effects.publicVariables.TryGetVariableValue(name, out object value), Is.True, name + " が Udon に入っていない");
                    Assert.That(value, Is.EqualTo(expected), name);
                }
            }
            finally
            {
                Object.DestroyImmediate(defaults);
            }
        }

        // ---- 履帯の表示の結線（基本演出 SPEC の FX-TRK-01・FX-OPT-01、TASKS の T7） ----

        private AnimationClip _leftClip;
        private AnimationClip _rightClip;

        private string TrackControllerPath => YakimaTankTrackDisplay.ControllerPath(_settings.outputPrefabPath);

        private AnimatorController TrackController()
        {
            return AssetDatabase.LoadAssetAtPath<AnimatorController>(TrackControllerPath);
        }

        private static AnimatorState TrackState(AnimatorController controller, int layer)
        {
            return controller.layers[layer].stateMachine.states[0].state;
        }

        /// <summary>UdonSharp はプログラムの既定値と同じ値を裏の Udon に書かないので、書かれていなければ既定値を読む（Udon が実際に使う値）。</summary>
        private static int TrackLayer(UdonBehaviour effects, string name)
        {
            return effects.publicVariables.TryGetVariableValue(name, out int layer) ? layer : YakimaTankTrackDisplay.UnusedLayer;
        }

        private static int LeftTrackLayer(UdonBehaviour effects) => TrackLayer(effects, nameof(YakimaTankVehicleEffects.leftTrackLayer));

        private static int RightTrackLayer(UdonBehaviour effects) => TrackLayer(effects, nameof(YakimaTankVehicleEffects.rightTrackLayer));

        private static SetupDiagnostic[] TrackWarnings(SetupResult result)
        {
            return result.Diagnostics
                .Where(d => d.Severity == SetupSeverity.Warning &&
                            (d.Field == nameof(YakimaTankSetupSettingsV0_8.leftTrackClip) || d.Field == nameof(YakimaTankSetupSettingsV0_8.rightTrackClip)))
                .ToArray();
        }

        /// <summary>
        /// 左右の履帯にシェイプキーのあるモデルの設定と、左の履帯の LeftTrack・右の履帯の RightTrack を動かすクリップ（クリップは設定に入れない）。
        /// sharedTrack なら、右のクリップも左の履帯の Renderer（同じ Renderer の別のシェイプキー）を動かす。
        /// </summary>
        private void UseTrackModel(bool sharedTrack = false, Action<Transform> editModel = null)
        {
            GameObject model = _workspace.CreateTrackModel(sharedTrack: sharedTrack);
            if (editModel != null)
            {
                model = TestWorkspace.EditModel(model, editModel);
            }

            _model = model;
            _settings = _workspace.CreateSettings(model, "TrackSettings");
            _leftClip = _workspace.CreateTrackClip("LeftClip", 1f, TestWorkspace.TrackShape(TestWorkspace.GeneratedLeftTrackPath, TestWorkspace.LeftTrackShape));
            _rightClip = _workspace.CreateTrackClip("RightClip", 2f,
                TestWorkspace.TrackShape(sharedTrack ? TestWorkspace.GeneratedLeftTrackPath : TestWorkspace.GeneratedRightTrackPath, TestWorkspace.RightTrackShape));
        }

        private static void AssertTrackLayers(AnimatorController controller)
        {
            Assert.That(controller.layers.Select(layer => layer.name), Is.EqualTo(new[] { "Left", "Right" }), "左右 2 レイヤー");
            Assert.That(controller.parameters, Is.Empty);
            foreach (AnimatorControllerLayer layer in controller.layers)
            {
                Assert.That(layer.stateMachine.name, Is.EqualTo(layer.name), layer.name + "：状態機械の名前もレイヤーと同じ（完全な状態名が「レイヤーの名前.Track」になる）");
                Assert.That(layer.defaultWeight, Is.EqualTo(1f), layer.name + "：レイヤーウェイト 1");
                Assert.That(layer.blendingMode, Is.EqualTo(AnimatorLayerBlendingMode.Override), layer.name);
                Assert.That(layer.stateMachine.states, Has.Length.EqualTo(1), layer.name + "：状態は 1 つ");
                AnimatorState state = layer.stateMachine.states[0].state;
                Assert.That(state.name, Is.EqualTo("Track"), layer.name);
                Assert.That(layer.stateMachine.defaultState, Is.SameAs(state), layer.name);
                Assert.That(state.speed, Is.EqualTo(0f), layer.name + "：状態速度 0");
                Assert.That(state.writeDefaultValues, Is.False, layer.name + "：Write Defaults オフ");
                Assert.That(state.transitions, Is.Empty, layer.name + "：遷移なし");
                Assert.That(layer.stateMachine.anyStateTransitions, Is.Empty, layer.name);
                Assert.That(layer.stateMachine.entryTransitions, Is.Empty, layer.name);
            }
        }

        [Test]
        public void 履帯のクリップがなくてもルートに無効の表示用Animatorと出力Prefabごとの左右2レイヤーのControllerを置き演出のUdonは左右とも使わない()
        {
            GameObject prefab = GenerateOrFail();

            Animator display = prefab.GetComponent<Animator>();
            Assert.That(display, Is.Not.Null, "ルートの表示用 Animator");
            Assert.That(prefab.GetComponentsInChildren<Animator>(true), Is.EqualTo(new[] { display }), "Animator はルートの 1 個だけ（テスト用のモデルは Animator を持たない）");
            Assert.That(display.enabled, Is.False, "使える側がなければ無効");
            Assert.That(display.applyRootMotion, Is.False, "Root Motion オフ");
            Assert.That(TrackControllerPath, Is.EqualTo(_workspace.Folder + "/Generated/Vehicle_YakimaTankTracks.controller"), "出力 Prefab と同じフォルダの、出力 Prefab の名前のついた Controller");
            AnimatorController controller = TrackController();
            Assert.That(display.runtimeAnimatorController, Is.SameAs(controller));
            AssertTrackLayers(controller);
            Assert.That(TrackState(controller, 0).motion, Is.Null, "左の状態はクリップを持たない");
            Assert.That(TrackState(controller, 1).motion, Is.Null, "右の状態はクリップを持たない");

            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
            Assert.That(Reference(effects, nameof(YakimaTankVehicleEffects.trackAnimator)), Is.SameAs(display));
            Assert.That(LeftTrackLayer(effects), Is.EqualTo(-1), "左は使わない");
            Assert.That(RightTrackLayer(effects), Is.EqualTo(-1), "右は使わない");
        }

        [Test]
        public void 左右のクリップを専用のControllerの左右の状態に結線し演出のUdonに生成したAnimatorと左右のレイヤーと状態のハッシュを渡す()
        {
            UseTrackModel();
            _settings.leftTrackClip = _leftClip;
            _settings.rightTrackClip = _rightClip;

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.True, result.Error);
            Assert.That(TrackWarnings(result), Is.Empty);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            Animator display = prefab.GetComponent<Animator>();
            Assert.That(display.enabled, Is.True, "使える側があれば有効");
            Assert.That(display.applyRootMotion, Is.False);
            AnimatorController controller = TrackController();
            Assert.That(display.runtimeAnimatorController, Is.SameAs(controller));
            AssertTrackLayers(controller);
            Assert.That(TrackState(controller, 0).motion, Is.SameAs(_leftClip), "左の状態に左のクリップ");
            Assert.That(TrackState(controller, 1).motion, Is.SameAs(_rightClip), "右の状態に右のクリップ");

            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
            Assert.That(Reference(effects, nameof(YakimaTankVehicleEffects.trackAnimator)), Is.SameAs(display));
            Assert.That(Value<int>(effects, nameof(YakimaTankVehicleEffects.leftTrackLayer)), Is.EqualTo(0));
            Assert.That(Value<int>(effects, nameof(YakimaTankVehicleEffects.leftTrackState)), Is.EqualTo(Animator.StringToHash("Left.Track")));
            Assert.That(Value<int>(effects, nameof(YakimaTankVehicleEffects.rightTrackLayer)), Is.EqualTo(1));
            Assert.That(Value<int>(effects, nameof(YakimaTankVehicleEffects.rightTrackState)), Is.EqualTo(Animator.StringToHash("Right.Track")));
        }

        [Test]
        public void 設定の対象が空ならクリップのバインドが生成した車両の中の1つのRendererに解ければ使い対象があればそのRendererと同じときだけ使う()
        {
            UseTrackModel();
            _settings.leftTrackClip = _leftClip;
            _settings.rightTrackClip = _rightClip;
            var leftTarget = _model.transform.Find(TestWorkspace.LeftTrackPath).GetComponent<SkinnedMeshRenderer>();
            var rightTarget = _model.transform.Find(TestWorkspace.RightTrackPath).GetComponent<SkinnedMeshRenderer>();
            foreach ((string pass, SkinnedMeshRenderer left, SkinnedMeshRenderer right, bool leftUsed) in new[]
                     {
                         ("対象が空", (SkinnedMeshRenderer)null, (SkinnedMeshRenderer)null, true),
                         ("対象がクリップの先と同じ", leftTarget, rightTarget, true),
                         ("左の対象がクリップの先と違う", rightTarget, rightTarget, false)
                     })
            {
                _settings.leftTrackTarget = left;
                _settings.rightTrackTarget = right;
                SetupResult result = YakimaTankSetupService.Generate(_settings);

                Assert.That(result.Succeeded, Is.True, pass + "：生成は止めない。" + result.Error);
                UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath));
                Assert.That(LeftTrackLayer(effects), Is.EqualTo(leftUsed ? 0 : -1), pass + "：左");
                Assert.That(TrackState(TrackController(), 0).motion, Is.SameAs(leftUsed ? _leftClip : null), pass + "：使わない側の状態はクリップを持たない");
                Assert.That(RightTrackLayer(effects), Is.EqualTo(1), pass + "：右");
                Assert.That(TrackWarnings(result).Select(d => d.Field), Is.EqualTo(leftUsed ? new string[0] : new[] { nameof(YakimaTankSetupSettingsV0_8.leftTrackClip) }), pass);
            }
        }

        [TestCase("見つからないパス")]
        [TestCase("同じ名前の兄弟があるパス")]
        [TestCase("元のモデルの外")]
        [TestCase("メッシュにないシェイプキー")]
        [TestCase("シェイプキー以外の値")]
        [TestCase("2つのRenderer")]
        [TestCase("アニメーションのイベント")]
        [TestCase("参照を入れ替えるカーブ")]
        public void 左のクリップが生成した車両の中の1つのRendererのシェイプキーだけに解けなければ左だけ使わずWarningで知らせ右は使う(string kind)
        {
            UseTrackModel(editModel: kind != "同じ名前の兄弟があるパス" ? null : root =>
            {
                GameObject twin = Object.Instantiate(root.Find(TestWorkspace.LeftTrackPath).gameObject, root);
                twin.name = TestWorkspace.LeftTrackPath;
            });
            EditorCurveBinding leftShape = TestWorkspace.TrackShape(TestWorkspace.GeneratedLeftTrackPath, TestWorkspace.LeftTrackShape);
            EditorCurveBinding rightShape = TestWorkspace.TrackShape(TestWorkspace.GeneratedRightTrackPath, TestWorkspace.RightTrackShape);
            AnimationClip bad;
            switch (kind)
            {
                case "見つからないパス":
                    bad = _workspace.CreateTrackClip("Bad", 1f, TestWorkspace.TrackShape("Model/NoSuchTrack", TestWorkspace.LeftTrackShape));
                    break;
                case "元のモデルの外":
                    bad = _workspace.CreateTrackClip("Bad", 1f, TestWorkspace.TrackShape(YakimaTankSetupService.EffectsName, TestWorkspace.LeftTrackShape));
                    break;
                case "メッシュにないシェイプキー":
                    bad = _workspace.CreateTrackClip("Bad", 1f, TestWorkspace.TrackShape(TestWorkspace.GeneratedLeftTrackPath, "NoSuchShape"));
                    break;
                case "シェイプキー以外の値":
                    bad = _workspace.CreateTrackClip("Bad", 1f, leftShape, EditorCurveBinding.FloatCurve(TestWorkspace.GeneratedLeftTrackPath, typeof(Transform), "m_LocalPosition.x"));
                    break;
                case "2つのRenderer":
                    bad = _workspace.CreateTrackClip("Bad", 1f, leftShape, rightShape);
                    break;
                case "アニメーションのイベント":
                    bad = _workspace.CreateTrackClip("Bad", 1f, leftShape);
                    AnimationUtility.SetAnimationEvents(bad, new[] { new AnimationEvent { time = 0.5f, functionName = "Noop" } });
                    break;
                case "参照を入れ替えるカーブ":
                    bad = _workspace.CreateTrackClip("Bad", 1f, leftShape);
                    AnimationUtility.SetObjectReferenceCurve(bad,
                        EditorCurveBinding.PPtrCurve(TestWorkspace.GeneratedLeftTrackPath, typeof(SkinnedMeshRenderer), "m_Materials.Array.data[0]"),
                        new[] { new ObjectReferenceKeyframe { time = 0f, value = AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat") } });
                    break;
                default:
                    bad = _leftClip;
                    break;
            }

            _settings.leftTrackClip = bad;
            _settings.rightTrackClip = _workspace.CreateTrackClip("Right", 2f, rightShape);
            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.True, "生成は止めない。" + result.Error);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
            Assert.That(LeftTrackLayer(effects), Is.EqualTo(-1), "左は使わない");
            Assert.That(TrackState(TrackController(), 0).motion, Is.Null, "左の状態はクリップを持たない（誤って動かさない）");
            Assert.That(RightTrackLayer(effects), Is.EqualTo(1), "右は使う");
            Assert.That(TrackState(TrackController(), 1).motion, Is.SameAs(_settings.rightTrackClip));
            Assert.That(prefab.GetComponent<Animator>().enabled, Is.True, "右を使うので有効");
            SetupDiagnostic[] warnings = TrackWarnings(result);
            Assert.That(warnings.Select(d => d.Field), Is.EqualTo(new[] { nameof(YakimaTankSetupSettingsV0_8.leftTrackClip) }), "左のクリップの Warning が 1 つ");
            Assert.That(warnings[0].Message, Does.StartWith("左の履帯のクリップを使えないので"));
        }

        [Test]
        public void 片側のクリップだけならその側だけを結線しほかの側の状態はクリップを持たず使わない([Values(true, false)] bool leftOnly)
        {
            UseTrackModel();
            _settings.leftTrackClip = leftOnly ? _leftClip : null;
            _settings.rightTrackClip = leftOnly ? null : _rightClip;

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.True, result.Error);
            Assert.That(TrackWarnings(result), Is.Empty, "空のクリップは Warning にしない");
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
            AnimatorController controller = TrackController();
            AssertTrackLayers(controller);
            Assert.That(LeftTrackLayer(effects), Is.EqualTo(leftOnly ? 0 : -1), "左");
            Assert.That(RightTrackLayer(effects), Is.EqualTo(leftOnly ? -1 : 1), "右");
            Assert.That(TrackState(controller, 0).motion, Is.SameAs(leftOnly ? _leftClip : null), "左の状態");
            Assert.That(TrackState(controller, 1).motion, Is.SameAs(leftOnly ? null : _rightClip), "右の状態");
            Assert.That(prefab.GetComponent<Animator>().enabled, Is.True);
        }

        [Test]
        public void 左右のクリップが同じRendererの別のシェイプキーを動かすなら両側とも使う()
        {
            UseTrackModel(sharedTrack: true);
            var shared = _model.transform.Find(TestWorkspace.LeftTrackPath).GetComponent<SkinnedMeshRenderer>();
            _settings.leftTrackClip = _leftClip;
            _settings.rightTrackClip = _rightClip;
            _settings.leftTrackTarget = shared;
            _settings.rightTrackTarget = shared;

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.True, result.Error);
            Assert.That(TrackWarnings(result), Is.Empty);
            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath));
            Assert.That(LeftTrackLayer(effects), Is.EqualTo(0));
            Assert.That(RightTrackLayer(effects), Is.EqualTo(1));
            Assert.That(TrackState(TrackController(), 0).motion, Is.SameAs(_leftClip));
            Assert.That(TrackState(TrackController(), 1).motion, Is.SameAs(_rightClip));
        }

        [Test]
        public void 左右のクリップが同じRendererの同じシェイプキーを動かすなら両側とも使わずWarningで知らせる()
        {
            UseTrackModel();
            _settings.leftTrackClip = _leftClip;
            _settings.rightTrackClip = _workspace.CreateTrackClip("SameAsLeft", 2f, TestWorkspace.TrackShape(TestWorkspace.GeneratedLeftTrackPath, TestWorkspace.LeftTrackShape));

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.True, result.Error);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
            Assert.That(LeftTrackLayer(effects), Is.EqualTo(-1), "左");
            Assert.That(RightTrackLayer(effects), Is.EqualTo(-1), "右");
            Assert.That(TrackState(TrackController(), 0).motion, Is.Null);
            Assert.That(TrackState(TrackController(), 1).motion, Is.Null);
            Assert.That(prefab.GetComponent<Animator>().enabled, Is.False);
            Assert.That(TrackWarnings(result).Select(d => d.Field),
                Is.EquivalentTo(new[] { nameof(YakimaTankSetupSettingsV0_8.leftTrackClip), nameof(YakimaTankSetupSettingsV0_8.rightTrackClip) }));
        }

        [Test]
        public void 生成し直してもControllerのGUIDと左右の状態を保ちクリップを外せば状態からも外してAnimatorを無効にする()
        {
            UseTrackModel();
            string guid = null;
            long leftState = 0;
            long rightState = 0;
            foreach ((string pass, bool withClips) in new[] { ("クリップあり", true), ("クリップを外す", false), ("クリップを戻す", true) })
            {
                _settings.leftTrackClip = withClips ? _leftClip : null;
                _settings.rightTrackClip = withClips ? _rightClip : null;
                GameObject prefab = GenerateOrFail();
                AnimatorController controller = TrackController();
                if (guid == null)
                {
                    guid = AssetDatabase.AssetPathToGUID(TrackControllerPath);
                    leftState = LocalId(TrackState(controller, 0));
                    rightState = LocalId(TrackState(controller, 1));
                }

                Assert.That(AssetDatabase.AssetPathToGUID(TrackControllerPath), Is.EqualTo(guid), pass + "：Controller の GUID");
                Assert.That(LocalId(TrackState(controller, 0)), Is.EqualTo(leftState), pass + "：左の状態のオブジェクト");
                Assert.That(LocalId(TrackState(controller, 1)), Is.EqualTo(rightState), pass + "：右の状態のオブジェクト");
                Assert.That(prefab.GetComponent<Animator>().runtimeAnimatorController, Is.SameAs(controller), pass);
                Assert.That(prefab.GetComponent<Animator>().enabled, Is.EqualTo(withClips), pass);
                Assert.That(TrackState(controller, 0).motion, Is.SameAs(withClips ? _leftClip : null), pass + "：左");
                Assert.That(TrackState(controller, 1).motion, Is.SameAs(withClips ? _rightClip : null), pass + "：右");
                UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
                Assert.That(LeftTrackLayer(effects), Is.EqualTo(withClips ? 0 : -1), pass);
                Assert.That(RightTrackLayer(effects), Is.EqualTo(withClips ? 1 : -1), pass);
            }
        }

        [Test]
        public void 元のモデルのAnimatorとControllerは変えず表示用のAnimatorは生成した車両のルートに別に置く()
        {
            AnimationClip originalClip = _workspace.CreateTrackClip("OriginalClip", 1f, TestWorkspace.TrackShape(TestWorkspace.LeftTrackPath, TestWorkspace.LeftTrackShape));
            AnimatorController original = AnimatorController.CreateAnimatorControllerAtPathWithClip(_workspace.Folder + "/Original.controller", originalClip);
            UseTrackModel(editModel: root => root.gameObject.AddComponent<Animator>().runtimeAnimatorController = original);
            _settings.leftTrackClip = _leftClip;
            _settings.rightTrackClip = _rightClip;
            string modelBefore = TestWorkspace.Hash(AssetDatabase.GetAssetPath(_model));
            string originalBefore = TestWorkspace.Hash(AssetDatabase.GetAssetPath(original));

            GenerateOrFail();
            GameObject prefab = GenerateOrFail();

            Assert.That(TestWorkspace.Hash(AssetDatabase.GetAssetPath(_model)), Is.EqualTo(modelBefore), "元のモデル");
            Assert.That(TestWorkspace.Hash(AssetDatabase.GetAssetPath(original)), Is.EqualTo(originalBefore), "元のモデルの Controller");
            Animator own = prefab.transform.Find(YakimaTankSetupService.ModelName).GetComponent<Animator>();
            Assert.That(own.runtimeAnimatorController, Is.SameAs(original), "生成した車両の中の元のモデルの Animator は元の Controller のまま");
            Animator display = prefab.GetComponent<Animator>();
            Assert.That(display, Is.Not.SameAs(own));
            Assert.That(display.runtimeAnimatorController, Is.SameAs(TrackController()));
            Assert.That(display.runtimeAnimatorController, Is.Not.SameAs(original));
        }

        [TestCase(false, TestName = "表示用のControllerの置き場所にこの出力Prefabが使っていないアセットがあれば生成せずそのファイルも変えない")]
        [TestCase(true, TestName = "表示用のControllerの置き場所に元のモデルのControllerがあれば生成せずそのファイルも変えない")]
        public void 表示用のControllerの置き場所にほかのアセットがあれば生成しない(bool modelController)
        {
            AssetDatabase.CreateFolder(_workspace.Folder, "Generated");
            AnimatorController other = AnimatorController.CreateAnimatorControllerAtPath(TrackControllerPath);
            if (modelController)
            {
                UseTrackModel(editModel: root => root.gameObject.AddComponent<Animator>().runtimeAnimatorController = other);
            }

            string before = TestWorkspace.Hash(TrackControllerPath);

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            SetupDiagnostic error = result.Diagnostics.Single(d => d.Severity == SetupSeverity.Error);
            Assert.That(error.Field, Is.EqualTo(nameof(YakimaTankSetupSettingsV0_8.outputPrefabPath)));
            Assert.That(error.Message, modelController ? Does.Contain("元のモデルの Controller") : Does.Contain("この出力 Prefab が使っていない"));
            Assert.That(TestWorkspace.Hash(TrackControllerPath), Is.EqualTo(before), "置き場所のファイルを変えない");
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), Is.Null, "Prefab も作らない");
        }

        [Test]
        public void 表示用のControllerを保存した後に失敗したらControllerとPrefabを前の中身に戻し前のPrefabは前のControllerと前のクリップを指したまま()
        {
            UseTrackModel();
            _settings.leftTrackClip = _leftClip;
            GenerateOrFail();
            string prefabBefore = TestWorkspace.Hash(_settings.outputPrefabPath);
            string controllerBefore = TestWorkspace.Hash(TrackControllerPath);
            string guid = AssetDatabase.AssetPathToGUID(TrackControllerPath);
            AnimationClip next = _workspace.CreateTrackClip("NextLeft", 1f, TestWorkspace.TrackShape(TestWorkspace.GeneratedLeftTrackPath, TestWorkspace.LeftTrackShape));
            _settings.leftTrackClip = next;
            _settings.rightTrackClip = _rightClip;
            bool written = false;
            YakimaTankSetupService.AfterTrackControllerSaveForTests = path =>
            {
                written = TestWorkspace.Hash(path) != controllerBefore;
                throw new InvalidOperationException("テストの失敗");
            };

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(written, Is.True, "新しい中身を保存した後に失敗させていない（判定にならない）");
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.RestoredPrevious, Is.True);
            Assert.That(TestWorkspace.Hash(TrackControllerPath), Is.EqualTo(controllerBefore), "Controller は前の中身");
            Assert.That(AssetDatabase.AssetPathToGUID(TrackControllerPath), Is.EqualTo(guid), "Controller の GUID は同じ");
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(prefabBefore), "Prefab は前の中身");
            AnimatorController controller = TrackController();
            Assert.That(TrackState(controller, 0).motion, Is.SameAs(_leftClip), "前のクリップ");
            Assert.That(TrackState(controller, 1).motion, Is.Null);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            Assert.That(prefab.GetComponent<Animator>().runtimeAnimatorController, Is.SameAs(controller), "前の Prefab は前の Controller を指す");
            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
            Assert.That(LeftTrackLayer(effects), Is.EqualTo(0));
            Assert.That(RightTrackLayer(effects), Is.EqualTo(-1));
        }

        [Test]
        public void 初めての生成で表示用のControllerを保存した後に失敗したら作ったControllerを消しPrefabも作らない()
        {
            UseTrackModel();
            _settings.leftTrackClip = _leftClip;
            bool written = false;
            YakimaTankSetupService.AfterTrackControllerSaveForTests = path =>
            {
                written = AssetDatabase.LoadAssetAtPath<AnimatorController>(path) != null;
                throw new InvalidOperationException("テストの失敗");
            };

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(written, Is.True, "Controller を作った後に失敗させていない（判定にならない）");
            Assert.That(result.Succeeded, Is.False);
            Assert.That(AssetDatabase.LoadMainAssetAtPath(TrackControllerPath), Is.Null, "作った Controller を消す");
            Assert.That(File.Exists(Path.GetFullPath(TrackControllerPath)), Is.False);
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath), Is.Null);
        }

        [Test]
        public void Prefabを保存した後の検査で失敗したら表示用のControllerも前の中身に戻す()
        {
            UseTrackModel();
            _settings.leftTrackClip = _leftClip;
            GenerateOrFail();
            string controllerBefore = TestWorkspace.Hash(TrackControllerPath);
            string prefabBefore = TestWorkspace.Hash(_settings.outputPrefabPath);
            _settings.leftTrackClip = null;
            _settings.rightTrackClip = _rightClip;
            YakimaTankSetupService.AfterSaveForTests = _ => throw new InvalidOperationException("テストの失敗");

            SetupResult result = YakimaTankSetupService.Generate(_settings);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.RestoredPrevious, Is.True);
            Assert.That(TestWorkspace.Hash(TrackControllerPath), Is.EqualTo(controllerBefore), "Controller は前の中身");
            Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(prefabBefore), "Prefab は前の中身");
            Assert.That(TrackState(TrackController(), 0).motion, Is.SameAs(_leftClip));
            Assert.That(TrackState(TrackController(), 1).motion, Is.Null);
        }

        // ---- 戦闘の演出の複製と結線（#15 SPEC 1.5、FX-PFB-01・FX-GEN-01・FX-OPT-01、#15 TASKS の S3） ----

        private sealed class CombatMaterials
        {
            public AudioClip Fire;
            public GameObject Flash;
            public GameObject Impact;
            public GameObject Smoke;
            public GameObject Burst;
        }

        /// <summary>発射音と 4 種の演出の Prefab。着弾・破壊中・破壊の瞬間は、素材の中に音源を持つ（着弾音などの代わり）。</summary>
        private CombatMaterials CreateCombatMaterials()
        {
            return new CombatMaterials
            {
                Fire = _workspace.CreateAudioClip("Fire"),
                Flash = _workspace.CreateEffectPrefab("Flash"),
                Impact = _workspace.CreateEffectPrefab("Impact", true),
                Smoke = _workspace.CreateEffectPrefab("Smoke", true),
                Burst = _workspace.CreateEffectPrefab("Burst", true)
            };
        }

        private void UseCombat(CombatMaterials materials, bool fire, bool flash, bool impact, bool smoke, bool burst)
        {
            _settings.fireClip = fire ? materials.Fire : null;
            _settings.muzzleFlashPrefab = flash ? materials.Flash : null;
            _settings.impactEffectPrefab = impact ? materials.Impact : null;
            _settings.destroyedEffectPrefab = smoke ? materials.Smoke : null;
            _settings.destroyedBurstPrefab = burst ? materials.Burst : null;
        }

        /// <summary>設定を保存して読み直してから生成し、生成した Prefab もファイルから読み直す。</summary>
        private GameObject GenerateFromSavedSettings()
        {
            TestWorkspace.Save(_settings);
            _settings = TestWorkspace.Reload(_settings);
            GenerateOrFail();
            AssetDatabase.ImportAsset(_settings.outputPrefabPath, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
        }

        /// <summary>Udon の参照。入っていないか、指す物がなければ null（UdonSharp は null の GameObject・Transform を書かない）。</summary>
        private static Object Optional(UdonBehaviour udon, string name)
        {
            return udon.publicVariables.TryGetVariableValue(name, out object value) && value is Object reference && reference != null ? reference : null;
        }

        private static GameObject[] ImpactSlots(UdonBehaviour effects)
        {
            return effects.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleEffects.impactSlots), out GameObject[] slots) && slots != null ? slots : new GameObject[0];
        }

        /// <summary>生成が置いた音源。素材の複製の中の音源は数えない。</summary>
        private static AudioSource[] GeneratedSources(GameObject prefab)
        {
            return prefab.GetComponentsInChildren<AudioSource>(true).Where(source => !PrefabUtility.IsPartOfPrefabInstance(source)).ToArray();
        }

        /// <summary>prefab の中の、material を入れ子の Prefab にした複製の数。</summary>
        private static int Clones(GameObject prefab, GameObject material)
        {
            return prefab.GetComponentsInChildren<Transform>(true)
                .Count(t => PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject) && PrefabUtility.GetCorrespondingObjectFromSource(t.gameObject) == material);
        }

        private static void AssertInactiveCloneOf(GameObject clone, GameObject material, string label)
        {
            Assert.That(clone, Is.Not.Null, label);
            Assert.That(clone.activeSelf, Is.False, label + "：初期は無効");
            Assert.That(PrefabUtility.IsAnyPrefabInstanceRoot(clone), Is.True, label + "：素材の入れ子の Prefab");
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(clone), Is.SameAs(material), label + "：素材");
            Assert.That(clone, Is.Not.SameAs(material), label + "：素材のアセットそのものを指さない");
        }

        /// <summary>素材があれば parent の子の name が素材の無効の複製 1 つで、演出の Udon の field がそれを指す。素材がなければ複製も参照もない。</summary>
        private static GameObject AssertClone(UdonBehaviour effects, string field, GameObject material, Transform parent, string name, string pass)
        {
            int count = parent == null ? 0 : parent.Cast<Transform>().Count(t => t.name == name);
            Object reference = Optional(effects, field);
            if (material == null)
            {
                Assert.That(count, Is.Zero, $"{pass}：素材のない {name} の複製");
                Assert.That(reference, Is.Null, $"{pass}：素材のない {field} の参照");
                return null;
            }

            Assert.That(count, Is.EqualTo(1), $"{pass}：{name} の複製の数");
            Assert.That(reference, Is.SameAs(parent.Find(name).gameObject), $"{pass}：{field} の参照");
            AssertInactiveCloneOf((GameObject)reference, material, $"{pass}：{name}");
            return (GameObject)reference;
        }

        /// <summary>
        /// 保存した Prefab の戦闘の演出が、今の設定の素材の物だけでできているか。武器と生存の状態は演出の Udon を指す。
        /// 生成が置く音源は、エンジン音と、発射音の素材があるときの発射音だけ。
        /// </summary>
        private void AssertCombat(GameObject prefab, string pass)
        {
            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
            UdonBehaviour weapon = Udon<YakimaTankWeaponSync>(prefab);
            Assert.That(Reference(weapon, nameof(YakimaTankWeaponSync.effects)), Is.SameAs(effects), pass + "：武器の同期から演出の Udon");
            Assert.That(Reference(Udon<YakimaTankLife>(prefab), nameof(YakimaTankLife.effects)), Is.SameAs(effects), pass + "：生存の状態から演出の Udon");

            var muzzle = (Transform)Reference(weapon, nameof(YakimaTankWeaponSync.muzzle));
            Transform fire = muzzle.Find(YakimaTankSetupService.FireEffectsName);
            Assert.That(fire != null, Is.EqualTo(_settings.muzzleFlashPrefab != null || _settings.fireClip != null), pass + "：砲口の子の FireEffects は閃光か発射音があるときだけ");
            Assert.That(muzzle.Cast<Transform>().Count(t => t.name == YakimaTankSetupService.FireEffectsName), Is.EqualTo(fire != null ? 1 : 0), pass);
            Assert.That(Optional(effects, nameof(YakimaTankVehicleEffects.fireEffects)), Is.SameAs(fire), pass + "：FireEffects の参照");
            if (fire != null)
            {
                Assert.That(Vector3.Distance(fire.position, muzzle.position), Is.LessThan(1e-4f), pass + "：FireEffects は砲口の位置");
                Assert.That(Quaternion.Angle(fire.rotation, muzzle.rotation), Is.LessThan(0.01f), pass + "：FireEffects は砲口の向き");
            }

            AssertClone(effects, nameof(YakimaTankVehicleEffects.muzzleFlash), _settings.muzzleFlashPrefab, fire, YakimaTankSetupService.FlashName, pass);

            var source = (AudioSource)Optional(effects, nameof(YakimaTankVehicleEffects.fireSource));
            if (_settings.fireClip == null)
            {
                Assert.That(source, Is.Null, pass + "：発射音の素材がなければ音源を指さない");
                Assert.That(fire == null || fire.Find(YakimaTankSetupService.FireSoundName) == null, Is.True, pass + "：発射音の素材がなければ音源を置かない");
            }
            else
            {
                Assert.That(source, Is.Not.Null, pass + "：発射音の音源");
                Assert.That(source.transform.parent, Is.SameAs(fire), pass);
                Assert.That(source.name, Is.EqualTo(YakimaTankSetupService.FireSoundName), pass);
                Assert.That(source.clip, Is.SameAs(_settings.fireClip), pass);
                Assert.That(source.loop, Is.False, pass);
                Assert.That(source.playOnAwake, Is.False, pass);
                Assert.That(source.spatialBlend, Is.EqualTo(1f), pass);
            }

            Transform impacts = effects.transform.Find(YakimaTankSetupService.ImpactsName);
            Assert.That(impacts != null, Is.EqualTo(_settings.impactEffectPrefab != null), pass + "：Effects の子の Impacts は着弾の素材があるときだけ");
            Assert.That(Optional(effects, nameof(YakimaTankVehicleEffects.impactContainer)), Is.SameAs(impacts), pass + "：Impacts の参照");
            GameObject[] slots = ImpactSlots(effects);
            int expected = _settings.impactEffectPrefab == null ? 0 : Shells(prefab);
            Assert.That(slots, Has.Length.EqualTo(expected), pass + "：着弾の複製の参照は砲弾と同じ数");
            if (impacts != null)
            {
                Assert.That(impacts.childCount, Is.EqualTo(expected), pass + "：Impacts の子は着弾の複製だけ");
                for (int index = 0; index < slots.Length; index++)
                {
                    Assert.That(slots[index], Is.SameAs(impacts.Find(YakimaTankSetupService.ImpactName + index)?.gameObject), $"{pass}：着弾の複製 {index}");
                    AssertInactiveCloneOf(slots[index], _settings.impactEffectPrefab, $"{pass}：着弾の複製 {index}");
                }
            }

            var body = prefab.transform.Find(YakimaTankSetupService.CollidersName + "/" + YakimaTankSetupService.BodyColliderName).GetComponent<BoxCollider>();
            Vector3 bodyCenter = body.transform.TransformPoint(body.center);
            foreach ((string field, GameObject material, string name) in new[]
                     {
                         (nameof(YakimaTankVehicleEffects.destroyedEffect), _settings.destroyedEffectPrefab, YakimaTankSetupService.DestroyedEffectName),
                         (nameof(YakimaTankVehicleEffects.destroyedBurst), _settings.destroyedBurstPrefab, YakimaTankSetupService.DestroyedBurstName)
                     })
            {
                GameObject clone = AssertClone(effects, field, material, effects.transform, name, pass);
                if (clone != null)
                {
                    Assert.That(Vector3.Distance(clone.transform.position, bodyCenter), Is.LessThan(1e-4f), $"{pass}：{name} は車体の中心");
                }
            }

            Assert.That(GeneratedSources(prefab).Select(s => s.name),
                Is.EquivalentTo(_settings.fireClip == null
                    ? new[] { YakimaTankSetupService.EngineSoundName }
                    : new[] { YakimaTankSetupService.EngineSoundName, YakimaTankSetupService.FireSoundName }),
                pass + "：生成が置く音源はエンジン音と、素材があるときの発射音だけ");
        }

        [TestCase(3f, 2, TestName = "全部の素材を指定すると閃光と着弾と破壊中と破壊の瞬間の複製を1とNと1と1だけ無効で置き保存して読み直しても参照が残る（N は 2）")]
        [TestCase(1f, 4, TestName = "全部の素材を指定すると閃光と着弾と破壊中と破壊の瞬間の複製を1とNと1と1だけ無効で置き保存して読み直しても参照が残る（N は 4）")]
        public void 全部の素材を指定すると複製を1とNと1と1だけ無効で置く(float reloadTime, int count)
        {
            CombatMaterials materials = CreateCombatMaterials();
            UseCombat(materials, true, true, true, true, true);
            _settings.reloadTime = reloadTime;

            GameObject prefab = GenerateFromSavedSettings();

            Assert.That(Shells(prefab), Is.EqualTo(count), "前提：砲弾の数");
            Assert.That(new[] { Clones(prefab, materials.Flash), Clones(prefab, materials.Impact), Clones(prefab, materials.Smoke), Clones(prefab, materials.Burst) },
                Is.EqualTo(new[] { 1, count, 1, 1 }), "閃光・着弾・破壊中・破壊の瞬間の複製の数");
            AssertCombat(prefab, "全部");
        }

        private GameObject CreatePenginFixture(string folder, string name)
        {
            if (!AssetDatabase.IsValidFolder(_workspace.Folder + "/" + folder))
            {
                AssetDatabase.CreateFolder(_workspace.Folder, folder);
            }

            GameObject prefab = _workspace.CreateEffectPrefab(name);
            string destination = $"{_workspace.Folder}/{folder}/{name}.prefab";
            Assert.That(AssetDatabase.MoveAsset(AssetDatabase.GetAssetPath(prefab), destination), Is.Empty);
            return AssetDatabase.LoadAssetAtPath<GameObject>(destination);
        }

        [Test]
        public void セットアップで新規作成すると四つの既定の演出が保存され発射音は空欄()
        {
            GameObject flash = CreatePenginFixture("OrdnanceVFX", "FX_TankGunMuzzle");
            GameObject impact = CreatePenginFixture("OrdnanceVFX", "FX_TankShellImpact");
            GameObject smoke = CreatePenginFixture("Fire", "FX_SmolderingWreck");
            GameObject burst = CreatePenginFixture("Explosion", "FX_GroundMedium");

            var created = YakimaTankSetupWindow.CreateSettingsAsset(_workspace.Folder + "/Prefilled.asset", _workspace.Folder);
            YakimaTankSetupSettingsV0_8 saved = TestWorkspace.Reload(created);

            Assert.That(saved.muzzleFlashPrefab, Is.SameAs(flash));
            Assert.That(saved.impactEffectPrefab, Is.SameAs(impact));
            Assert.That(saved.destroyedEffectPrefab, Is.SameAs(smoke));
            Assert.That(saved.destroyedBurstPrefab, Is.SameAs(burst));
            Assert.That(saved.fireClip, Is.Null);
        }

        [Test]
        public void 既定の演出の素材がなくても空欄の設定を作成できValidatorは空欄を許す()
        {
            var created = YakimaTankSetupWindow.CreateSettingsAsset(_workspace.Folder + "/Unfilled.asset", _workspace.Folder);
            YakimaTankSetupSettingsV0_8 saved = TestWorkspace.Reload(created);

            Assert.That(new Object[] { saved.muzzleFlashPrefab, saved.impactEffectPrefab,
                saved.destroyedEffectPrefab, saved.destroyedBurstPrefab, saved.fireClip }, Is.All.Null);

            saved.modelPrefab = _settings.modelPrefab;
            saved.body = _settings.body;
            saved.leftWheels = _settings.leftWheels;
            saved.rightWheels = _settings.rightWheels;
            saved.turrets = _settings.turrets;
            saved.outputPrefabPath = _settings.outputPrefabPath;
            var diagnostics = YakimaTankSetupValidator.Validate(saved);
            Assert.That(YakimaTankSetupValidator.HasErrors(diagnostics), Is.False, string.Join("\n", diagnostics));
        }

        [Test]
        public void 既存設定では割り当てと発射音を保ち見つかった空欄だけを追加し解除後の再生成でも空欄のまま()
        {
            CreatePenginFixture("OrdnanceVFX", "FX_TankGunMuzzle");
            GameObject impact = CreatePenginFixture("OrdnanceVFX", "FX_TankShellImpact");
            GameObject customFlash = _workspace.CreateEffectPrefab("CustomFlash");
            AudioClip customSound = _workspace.CreateAudioClip("CustomFire");
            _settings.muzzleFlashPrefab = customFlash;
            _settings.fireClip = customSound;

            var serialized = new SerializedObject(_settings);
            Assert.That(YakimaTankSetupWindow.FillCombatEffectDefaults(serialized, _workspace.Folder), Is.EqualTo(1));
            serialized.ApplyModifiedProperties();

            Assert.That(_settings.muzzleFlashPrefab, Is.SameAs(customFlash));
            Assert.That(_settings.fireClip, Is.SameAs(customSound));
            Assert.That(_settings.impactEffectPrefab, Is.SameAs(impact));
            Assert.That(_settings.destroyedEffectPrefab, Is.Null);
            Assert.That(_settings.destroyedBurstPrefab, Is.Null);
            AssertCombat(GenerateFromSavedSettings(), "空欄の着弾を追加したとき");

            var cleared = new SerializedObject(_settings);
            cleared.FindProperty(nameof(YakimaTankSetupSettingsV0_8.impactEffectPrefab)).objectReferenceValue = null;
            cleared.ApplyModifiedProperties();
            SetupResult result = YakimaTankTrackClipSetup.GenerateVehicle(_settings, null, null, out _, root: _workspace.Folder);
            Assert.That(result.Succeeded, Is.True, result.Error);
            _settings = TestWorkspace.Reload(_settings);
            GameObject regenerated = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);

            Assert.That(_settings.impactEffectPrefab, Is.Null);
            Assert.That(Clones(regenerated, impact), Is.Zero);
            AssertCombat(regenerated, "着弾の設定を解除したとき");
        }

        [TestCase("音だけ")]
        [TestCase("煙だけ")]
        [TestCase("全部空")]
        public void 素材の一部か全部が空なら指定した物の複製と音源だけを置き空の物は置かず指さない(string kind)
        {
            CombatMaterials materials = CreateCombatMaterials();
            UseCombat(materials, kind == "音だけ", false, false, kind == "煙だけ", false);

            GameObject prefab = GenerateFromSavedSettings();

            AssertCombat(prefab, kind);
            Assert.That(new[] { Clones(prefab, materials.Flash), Clones(prefab, materials.Impact), Clones(prefab, materials.Smoke), Clones(prefab, materials.Burst) },
                Is.EqualTo(new[] { 0, 0, kind == "煙だけ" ? 1 : 0, 0 }), "閃光・着弾・破壊中・破壊の瞬間の複製の数");
            int sources = kind == "全部空" ? 1 : 2;
            Assert.That(prefab.GetComponentsInChildren<AudioSource>(true), Has.Length.EqualTo(sources),
                "車両の音源（全部空ならエンジン音だけ。音だけなら発射音、煙だけなら煙の素材の中の音が 1 つ増える）");
            if (kind == "全部空")
            {
                UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
                Assert.That(effects.transform.Cast<Transform>().Select(t => t.name), Is.EqualTo(new[] { YakimaTankSetupService.EngineSoundName }), "Effects の子はエンジン音だけ");
                var muzzle = (Transform)Reference(Udon<YakimaTankWeaponSync>(prefab), nameof(YakimaTankWeaponSync.muzzle));
                Assert.That(muzzle.childCount, Is.Zero, "砲口の下に何も置かない");
            }
        }

        [Test]
        public void 素材を替えたり外したり砲弾の数を変えて生成し直すと前の複製と音源を残さず同じ素材の複製は中のオブジェクトを保つ()
        {
            CombatMaterials materials = CreateCombatMaterials();
            UseCombat(materials, true, true, true, true, true);
            GameObject first = GenerateOrFail();
            AssertCombat(first, "1 回目");
            UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(first);
            long flash = LocalId(Optional(effects, nameof(YakimaTankVehicleEffects.muzzleFlash)));
            long impact = LocalId(ImpactSlots(effects)[0]);
            long smoke = LocalId(Optional(effects, nameof(YakimaTankVehicleEffects.destroyedEffect)));
            long burst = LocalId(Optional(effects, nameof(YakimaTankVehicleEffects.destroyedBurst)));
            long fire = LocalId(Optional(effects, nameof(YakimaTankVehicleEffects.fireSource)));

            _settings.reloadTime = 1f;
            GameObject second = GenerateOrFail();
            AssertCombat(second, "砲弾を 4 つにした");
            effects = Udon<YakimaTankVehicleEffects>(second);
            Assert.That(LocalId(Optional(effects, nameof(YakimaTankVehicleEffects.muzzleFlash))), Is.EqualTo(flash), "同じ素材の閃光の複製を保つ");
            Assert.That(LocalId(ImpactSlots(effects)[0]), Is.EqualTo(impact), "同じ素材の着弾の複製を保つ");
            Assert.That(LocalId(Optional(effects, nameof(YakimaTankVehicleEffects.destroyedEffect))), Is.EqualTo(smoke));
            Assert.That(LocalId(Optional(effects, nameof(YakimaTankVehicleEffects.destroyedBurst))), Is.EqualTo(burst));
            Assert.That(LocalId(Optional(effects, nameof(YakimaTankVehicleEffects.fireSource))), Is.EqualTo(fire), "発射音の音源を保つ");

            _settings.reloadTime = 3f;
            GameObject third = GenerateOrFail();
            AssertCombat(third, "砲弾を 2 つに戻した");
            Assert.That(Clones(third, materials.Impact), Is.EqualTo(2), "余った着弾の複製が残った");

            GameObject otherFlash = _workspace.CreateEffectPrefab("OtherFlash");
            _settings.muzzleFlashPrefab = otherFlash;
            _settings.fireClip = null;
            _settings.impactEffectPrefab = null;
            SetupResult swapped = YakimaTankSetupService.Generate(_settings);
            Assert.That(swapped.Succeeded, Is.True, swapped.Error);
            GameObject fourth = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            AssertCombat(fourth, "閃光を替え、発射音と着弾を外した");
            Assert.That(Clones(fourth, materials.Flash), Is.Zero, "前の素材の閃光の複製が残った");
            Assert.That(Clones(fourth, materials.Impact), Is.Zero, "外した着弾の複製が残った");
            Assert.That(swapped.Removed, Has.Some.Contains(YakimaTankSetupService.FireSoundName), "発射音の音源を消したことを知らせる");
            Assert.That(swapped.Removed, Has.Some.Contains(YakimaTankSetupService.ImpactsName), "着弾の複製を消したことを知らせる");

            UseCombat(materials, false, false, false, false, false);
            GameObject last = GenerateOrFail();
            AssertCombat(last, "全部外した");
            Assert.That(Clones(last, otherFlash) + Clones(last, materials.Smoke) + Clones(last, materials.Burst), Is.Zero, "外した複製が残った");
            Assert.That(last.GetComponentsInChildren<AudioSource>(true), Has.Length.EqualTo(1), "エンジン音のほかの音源が残った");
        }

        [Test]
        public void 二台に同じ素材を指定しても演出の参照はそれぞれの車両の中の複製だけを指し素材や別の車両を指さない()
        {
            CombatMaterials materials = CreateCombatMaterials();
            UseCombat(materials, true, true, true, true, true);
            YakimaTankSetupSettingsV0_8 other = _workspace.CreateSettings(_model, "OtherSettings");
            other.outputPrefabPath = _workspace.Folder + "/Generated/OtherVehicle.prefab";
            other.fireClip = _settings.fireClip;
            other.muzzleFlashPrefab = _settings.muzzleFlashPrefab;
            other.impactEffectPrefab = _settings.impactEffectPrefab;
            other.destroyedEffectPrefab = _settings.destroyedEffectPrefab;
            other.destroyedBurstPrefab = _settings.destroyedBurstPrefab;

            GameObject first = GenerateOrFail();
            SetupResult result = YakimaTankSetupService.Generate(other);
            Assert.That(result.Succeeded, Is.True, result.Error);
            GameObject second = AssetDatabase.LoadAssetAtPath<GameObject>(other.outputPrefabPath);

            Object[] References(GameObject prefab)
            {
                UdonBehaviour effects = Udon<YakimaTankVehicleEffects>(prefab);
                return new[]
                    {
                        nameof(YakimaTankVehicleEffects.fireEffects), nameof(YakimaTankVehicleEffects.muzzleFlash), nameof(YakimaTankVehicleEffects.fireSource),
                        nameof(YakimaTankVehicleEffects.impactContainer), nameof(YakimaTankVehicleEffects.destroyedEffect), nameof(YakimaTankVehicleEffects.destroyedBurst)
                    }
                    .Select(name => Optional(effects, name))
                    .Concat(ImpactSlots(effects))
                    .ToArray();
            }

            Object[] firstReferences = References(first);
            Object[] secondReferences = References(second);
            Object[] assets = { materials.Fire, materials.Flash, materials.Impact, materials.Smoke, materials.Burst };
            foreach ((GameObject prefab, Object[] references, string label) in new[] { (first, firstReferences, "1 台目"), (second, secondReferences, "2 台目") })
            {
                Assert.That(references, Has.Length.EqualTo(6 + Shells(prefab)), label);
                foreach (Object reference in references)
                {
                    Transform target = reference is GameObject gameObject ? gameObject.transform : ((Component)reference).transform;
                    Assert.That(target.IsChildOf(prefab.transform), Is.True, $"{label}：{reference.name} が自分の車両の外を指す");
                    Assert.That(assets, Has.No.Member(reference), $"{label}：素材のアセットを指す");
                }
            }

            Assert.That(firstReferences.Intersect(secondReferences), Is.Empty, "2 台で同じ複製を指す");
        }

        [Test]
        public void 閃光の素材にMuzzleを含む名前やメッシュやコライダーがあっても生成し直して砲口と乗車の判定とHPのバーは変わらず素材のコライダーに触れない()
        {
            GameObject before = GenerateOrFail();
            Vector3 muzzle = MuzzleInRoot(before);
            var area = Udon<YakimaTankBoarding>(before).GetComponent<BoxCollider>();
            (Vector3 center, Vector3 size) boarding = (area.center, area.size);
            Vector3 bar = before.transform.Find(YakimaTankSetupService.HealthBarName).localPosition;

            _settings.muzzleFlashPrefab = _workspace.CreateEffectPrefab("MuzzleFlash", edit: root =>
            {
                // 砲口の 3 m 前に、名前に Muzzle を含み、メッシュとトリガーでないコライダーを持つ子。
                var sparks = new GameObject("MuzzleSparks");
                SceneManager.MoveGameObjectToScene(sparks, root.gameObject.scene);
                sparks.transform.SetParent(root, false);
                sparks.transform.localPosition = new Vector3(0f, 0f, 3f);
                sparks.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
                sparks.AddComponent<BoxCollider>();
            });
            foreach (string pass in new[] { "閃光を足す", "生成し直す" })
            {
                GameObject prefab = GenerateOrFail();
                Assert.That(Vector3.Distance(MuzzleInRoot(prefab), muzzle), Is.LessThan(1e-4f), pass + "：砲口が動いた " + MuzzleInRoot(prefab).ToString("F3"));
                area = Udon<YakimaTankBoarding>(prefab).GetComponent<BoxCollider>();
                Assert.That(Vector3.Distance(area.center, boarding.center) + Vector3.Distance(area.size, boarding.size), Is.LessThan(1e-4f), pass + "：乗車の判定が変わった");
                Assert.That(Vector3.Distance(prefab.transform.Find(YakimaTankSetupService.HealthBarName).localPosition, bar), Is.LessThan(1e-4f), pass + "：HP のバーが動いた");
                var flash = (GameObject)Optional(Udon<YakimaTankVehicleEffects>(prefab), nameof(YakimaTankVehicleEffects.muzzleFlash));
                Assert.That(flash.GetComponentInChildren<BoxCollider>(true).enabled, Is.True, pass + "：素材の複製のコライダーを変えた");
            }
        }

        private static Vector3 MuzzleInRoot(GameObject prefab)
        {
            var muzzle = (Transform)Reference(Udon<YakimaTankWeaponSync>(prefab), nameof(YakimaTankWeaponSync.muzzle));
            return prefab.transform.InverseTransformPoint(muzzle.position);
        }
    }
}
