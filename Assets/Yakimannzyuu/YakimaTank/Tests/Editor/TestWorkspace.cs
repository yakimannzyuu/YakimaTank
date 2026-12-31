using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>
    /// テスト用の一時フォルダと、立方体と円柱だけでできた戦車のモデル（権利上公開できる素材）。
    /// 左右の転輪は同じ名前「Wheel」を 3 つずつ並べ、名前だけでは区別できないモデルにしている。
    /// </summary>
    public sealed class TestWorkspace : IDisposable
    {
        public const string Root = "Assets/__YakimaTankTests";
        public const float WheelRadius = 0.4f;
        public const string TurretPath = "Hull/Turret";
        public const string BarrelPath = "Hull/Turret/Barrel";

        /// <summary>砲身の前の端（砲口）の、車体から見た z。</summary>
        public const float BarrelFront = 2.8f;

        /// <summary>砲塔の上面の高さ。車体の上 1.5 m に、縦 0.6 を車体の 0.8 倍した 0.48 の半分を足す。</summary>
        public const float TurretTop = 1.74f;

        public TestWorkspace(string name = null)
        {
            if (!AssetDatabase.IsValidFolder(Root))
            {
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(Root));
            }

            string folderName = name ?? Guid.NewGuid().ToString("N").Substring(0, 8);
            Folder = Root + "/" + folderName;
            if (!AssetDatabase.IsValidFolder(Folder))
            {
                AssetDatabase.CreateFolder(Root, folderName);
            }
        }

        public string Folder { get; }

        public string OutputPath => Folder + "/Generated/Vehicle.prefab";

        /// <summary>演出の部位のあるモデル（<see cref="CreateModel"/> の withEffectParts）の、左右の履帯の SkinnedMeshRenderer。</summary>
        public const string LeftTrackPath = "LeftTrack";
        public const string RightTrackPath = "RightTrack";

        /// <summary>生成車両のルートから見た、左右の履帯の SkinnedMeshRenderer のパス（クリップのバインドのパス）。</summary>
        public const string GeneratedLeftTrackPath = "Model/" + LeftTrackPath;
        public const string GeneratedRightTrackPath = "Model/" + RightTrackPath;

        /// <summary>
        /// rootRotation は、FBX の軸の変換のようにモデルのルート自身が持つ回転。
        /// withColliders なら、車体にトリガーでない BoxCollider、砲塔にトリガーの SphereCollider を残す（コライダー付きのモデル）。
        /// withEffectParts なら、左右の履帯（メッシュのない SkinnedMeshRenderer）と、回すだけの輪（LeftExtra に 2 つ・RightExtra に 1 つ）を足す。
        /// </summary>
        public GameObject CreateModel(string name = "TestTank", Quaternion? rootRotation = null, bool withColliders = false, bool withEffectParts = false)
        {
            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                GameObject root = Node(preview, name, null, Vector3.zero);
                root.transform.localRotation = rootRotation ?? Quaternion.identity;
                GameObject hull = Primitive(preview, PrimitiveType.Cube, "Hull", root.transform, new Vector3(0f, 0.9f, 0f), new Vector3(2f, 0.8f, 4f));
                GameObject turret = Primitive(preview, PrimitiveType.Cube, "Turret", hull.transform, new Vector3(0f, 0.75f, 0f), new Vector3(0.6f, 0.6f, 0.4f));

                // 砲身は砲塔の前の面から前へ 2 m（車体の前端より 0.8 m 前まで突き出す）。砲塔の拡大縮小（1.2, 0.48, 1.6）を打ち消した大きさ。
                Primitive(preview, PrimitiveType.Cube, "Barrel", turret.transform, new Vector3(0f, 0f, 1.125f), new Vector3(0.125f, 0.3125f, 1.25f));
                if (withColliders)
                {
                    hull.AddComponent<BoxCollider>();
                    turret.AddComponent<SphereCollider>().isTrigger = true;
                }
                AddWheels(preview, root.transform);
                if (withEffectParts)
                {
                    AddEffectParts(preview, root.transform);
                }

                string path = Folder + "/" + name + ".prefab";
                GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
                Object.DestroyImmediate(root);
                return prefab;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        /// <summary>メッシュのない転輪のボーンを持つモデル（<see cref="CreateBoneWheelModel"/>）の、左右の輪の親。</summary>
        public const string LeftWheelsRootPath = "Armature/Wheels_Root.L";
        public const string RightWheelsRootPath = "Armature/Wheels_Root.R";

        /// <summary>
        /// 左右の親の直下に、起動輪・誘導輪・転輪 3 つ（Wheel.001〜003。前から順）のボーンが並ぶモデル。
        /// 起動輪と誘導輪の下にだけメッシュがあり、どのボーンの先にも末端のボーン（…_end）が付く。
        /// </summary>
        public GameObject CreateBoneWheelModel(string name = "BoneTank")
        {
            return EditModel(CreateModel(name), root =>
            {
                Transform armature = Bone("Armature", root, Vector3.zero);
                foreach ((string side, string letter, float x) in new[] { ("Left", "L", -1.15f), ("Right", "R", 1.15f) })
                {
                    Transform old = root.Find(side);
                    Transform[] meshes = Children(old);
                    Transform parent = Bone("Wheels_Root." + letter, armature, Vector3.zero);
                    AddRim(parent, "DriveSprocket." + letter, new Vector3(x, 0.6f, 2f), meshes[0]);
                    AddRim(parent, "IdlerWheel." + letter, new Vector3(x, 0.6f, -2f), meshes[1]);
                    for (int number = 1; number <= 3; number++)
                    {
                        AddEnds(Bone($"Wheel.{number:000}", parent, new Vector3(x, WheelRadius, 1.2f * (2 - number))));
                    }

                    Object.DestroyImmediate(old.gameObject);
                }
            });
        }

        private static void AddRim(Transform parent, string name, Vector3 position, Transform mesh)
        {
            Transform bone = Bone(name, parent, position);
            AddEnds(bone);
            mesh.name = "Radius";
            mesh.SetParent(bone, false);
            mesh.localPosition = Vector3.zero;
        }

        private static void AddEnds(Transform bone)
        {
            Transform end = Bone(bone.name + "_end", bone, new Vector3(0f, 0.1f, 0f));
            Bone(end.name + "_end", end, new Vector3(0f, 0.1f, 0f));
        }

        private static Transform Bone(string name, Transform parent, Vector3 position)
        {
            Transform bone = new GameObject(name).transform;
            bone.SetParent(parent, false);
            bone.localPosition = position;
            return bone;
        }

        /// <summary>メッシュのない親のモデルで、車体のメッシュの前端と上端。</summary>
        public const float MeshlessHullFront = 2f;
        public const float MeshlessHullTop = 1.3f;

        /// <summary>メッシュのない親のモデルで、砲塔のメッシュの上面の中央（砲身を含めない座席の自動の位置）。</summary>
        public static readonly Vector3 MeshlessTurretTop = new Vector3(0f, 1.7f, -0.5f);

        /// <summary>
        /// 車体と砲塔が、メッシュを持たない親のモデル。Body の下に車体のメッシュと砲塔、砲塔の下に砲塔のメッシュと、
        /// 車体の前端（z = 2）より 3 m 前（z = 5）まで突き出す砲身を置く。withHullMesh を外すと、車体の下は砲塔だけになる。
        /// </summary>
        public GameObject CreateMeshlessParentModel(string name = "MeshlessParentTank", bool withHullMesh = true)
        {
            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                GameObject root = Node(preview, name, null, Vector3.zero);
                GameObject body = Node(preview, "Body", root.transform, Vector3.zero);
                if (withHullMesh)
                {
                    Primitive(preview, PrimitiveType.Cube, "HullMesh", body.transform, new Vector3(0f, 0.9f, 0f), new Vector3(2f, 0.8f, 4f));
                }

                GameObject turret = Node(preview, "Turret", body.transform, new Vector3(0f, 1.5f, -0.5f));
                Primitive(preview, PrimitiveType.Cube, "TurretMesh", turret.transform, Vector3.zero, new Vector3(1.2f, 0.4f, 1.6f));
                Primitive(preview, PrimitiveType.Cube, "Barrel", turret.transform, new Vector3(0f, 0f, 3.15f), new Vector3(0.15f, 0.15f, 4.7f));
                AddWheels(preview, root.transform);

                string path = Folder + "/" + name + ".prefab";
                GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
                Object.DestroyImmediate(root);
                return prefab;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        /// <summary>
        /// 砲塔と砲身を空の GameObject（ボーンの代わり）で回すモデル。砲塔と砲身の下にメッシュはなく（砲塔のメッシュはルートの下）、
        /// 砲身の下に砲口の印（MuzzlePosition。車体から見て z = <see cref="BarrelFront"/>）がある。
        /// </summary>
        public GameObject CreateRiggedModel(string name = "RiggedTank")
        {
            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                GameObject root = Node(preview, name, null, Vector3.zero);
                Primitive(preview, PrimitiveType.Cube, "Hull", root.transform, new Vector3(0f, 0.9f, 0f), new Vector3(2f, 0.8f, 4f));
                Primitive(preview, PrimitiveType.Cube, "TurretMesh", root.transform, new Vector3(0f, 1.5f, 0f), new Vector3(1.2f, 0.48f, 1.6f));
                GameObject armature = Node(preview, "Armature", root.transform, Vector3.zero);
                GameObject turretPivot = Node(preview, "TurretPivot", armature.transform, new Vector3(0f, 1.5f, 0f));
                GameObject gunPivot = Node(preview, "GunPivot", turretPivot.transform, new Vector3(0f, 0f, 0.8f));
                Node(preview, "MuzzlePosition", gunPivot.transform, new Vector3(0f, 0f, BarrelFront - 0.8f));
                AddWheels(preview, root.transform);

                string path = Folder + "/" + name + ".prefab";
                GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
                Object.DestroyImmediate(root);
                return prefab;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        /// <summary><see cref="CreateRiggedModel"/> の対応を全部埋めた設定（砲塔と砲身は空の GameObject）。</summary>
        public YakimaTankSetupSettingsV0_8 CreateRiggedSettings(GameObject model, string name = "RiggedSettings")
        {
            YakimaTankSetupSettingsV0_8 settings = CreateSettings(model, name);
            settings.turrets = Turret(model.transform.Find("Armature/TurretPivot"), model.transform.Find("Armature/TurretPivot/GunPivot"));
            EditorUtility.SetDirty(settings);
            return settings;
        }

        /// <summary><see cref="CreateMeshlessParentModel"/> の対応を全部埋めた設定（砲身も対応させる）。</summary>
        public YakimaTankSetupSettingsV0_8 CreateMeshlessParentSettings(GameObject model, string name = "MeshlessParentSettings")
        {
            YakimaTankSetupSettingsV0_8 settings = CreateSettings(model, name);
            settings.body = model.transform.Find("Body");
            settings.turrets = Turret(model.transform.Find("Body/Turret"), model.transform.Find("Body/Turret/Barrel"));
            EditorUtility.SetDirty(settings);
            return settings;
        }

        /// <summary><see cref="AddSiblingMuzzle"/> の、砲身と砲口の共通の親。</summary>
        public const string GunPath = "Hull/Turret/Gun";

        /// <summary><see cref="CreateModel"/> の砲身を、砲塔の下の空の親 Gun の下へ移し、砲身の兄弟に砲口の部位 Tip を置く。</summary>
        public static GameObject AddSiblingMuzzle(GameObject model)
        {
            return EditModel(model, root =>
            {
                Transform gun = Bone("Gun", root.Find(TurretPath), Vector3.zero);
                root.Find(BarrelPath).SetParent(gun, false);
                Bone("Tip", gun, new Vector3(0f, 0f, 1.75f));
            });
        }

        private static void AddWheels(Scene scene, Transform root)
        {
            GameObject left = Node(scene, "Left", root, Vector3.zero);
            GameObject right = Node(scene, "Right", root, Vector3.zero);
            foreach (float z in new[] { -1.2f, 0f, 1.2f })
            {
                Wheel(scene, left.transform, new Vector3(-1.15f, WheelRadius, z));
                Wheel(scene, right.transform, new Vector3(1.15f, WheelRadius, z));
            }
        }

        private static void AddEffectParts(Scene scene, Transform root)
        {
            Node(scene, LeftTrackPath, root, new Vector3(-1.15f, WheelRadius, 0f)).AddComponent<SkinnedMeshRenderer>();
            Node(scene, RightTrackPath, root, new Vector3(1.15f, WheelRadius, 0f)).AddComponent<SkinnedMeshRenderer>();
            GameObject leftExtra = Node(scene, "LeftExtra", root, Vector3.zero);
            GameObject rightExtra = Node(scene, "RightExtra", root, Vector3.zero);
            Wheel(scene, leftExtra.transform, new Vector3(-1.15f, 0.6f, -2f));
            Wheel(scene, leftExtra.transform, new Vector3(-1.15f, 0.6f, 2f));
            Wheel(scene, rightExtra.transform, new Vector3(1.15f, 0.6f, 2f));
        }

        /// <summary>無音の WAV（既定は 0.1 秒）を置き、AudioClip として読み込む。</summary>
        public AudioClip CreateAudioClip(string name, float seconds = 0.1f)
        {
            const int sampleRate = 8000;
            int samples = Mathf.RoundToInt(sampleRate * seconds);
            string path = Folder + "/" + name + ".wav";
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + samples * 2);
                writer.Write(Encoding.ASCII.GetBytes("WAVE"));
                writer.Write(Encoding.ASCII.GetBytes("fmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(sampleRate);
                writer.Write(sampleRate * 2);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(samples * 2);
                writer.Write(new byte[samples * 2]);
                writer.Flush();
                File.WriteAllBytes(path, stream.ToArray());
            }

            AssetDatabase.ImportAsset(path);
            return AssetDatabase.LoadAssetAtPath<AudioClip>(path);
        }

        /// <summary>
        /// 1 つのファイルに AnimationClip を並べる（FBX の中の複数のクリップの代わり）。主のアセットはファイル名のクリップで、
        /// names のクリップはその下のサブアセット。返すのは names のクリップ（同じ順）。
        /// </summary>
        public AnimationClip[] CreateClips(string fileName, params string[] names)
        {
            var main = new AnimationClip { name = fileName };
            AssetDatabase.CreateAsset(main, Folder + "/" + fileName + ".anim");
            AnimationClip[] clips = names.Select(clipName => new AnimationClip { name = clipName }).ToArray();
            foreach (AnimationClip clip in clips)
            {
                AssetDatabase.AddObjectToAsset(clip, main);
            }

            AssetDatabase.SaveAssetIfDirty(main);
            return clips;
        }

        /// <summary>履帯のクリップ（<see cref="CreateTrackClip"/>）が位相 0 と 1 で入れる重み。位相 0 でも 0 にしないのは、既定の状態が評価されたことも重みで分かるようにするため（T1 と同じ）。</summary>
        public const float TrackBaseWeight = 10f;
        public const float TrackSpanWeight = 80f;

        /// <summary><see cref="CreateTrackModel"/> の左右の履帯のメッシュのシェイプキー。</summary>
        public const string LeftTrackShape = "LeftTrack";
        public const string RightTrackShape = "RightTrack";

        /// <summary>
        /// 演出の部位のあるモデル（<see cref="CreateModel"/> の withEffectParts）の左右の履帯に、シェイプキーを持つメッシュを入れたモデル。
        /// 左の履帯は <see cref="LeftTrackShape"/>、右の履帯は <see cref="RightTrackShape"/> を持つ。sharedTrack なら、左の履帯の Renderer だけで両方のシェイプキーを持つ。
        /// </summary>
        public GameObject CreateTrackModel(string name = "TrackTank", bool sharedTrack = false)
        {
            Mesh left = sharedTrack ? CreateShapeMesh(name + "Shared", LeftTrackShape, RightTrackShape) : CreateShapeMesh(name + "Left", LeftTrackShape);
            Mesh right = CreateShapeMesh(name + "Right", RightTrackShape);
            return EditModel(CreateModel(name, withEffectParts: true), root =>
            {
                root.Find(LeftTrackPath).GetComponent<SkinnedMeshRenderer>().sharedMesh = left;
                root.Find(RightTrackPath).GetComponent<SkinnedMeshRenderer>().sharedMesh = right;
            });
        }

        /// <summary>三角形 1 枚に、名前の違うシェイプキーを並べたメッシュ。どのシェイプキーも重み 100 で同じ形にずらす。</summary>
        public Mesh CreateShapeMesh(string name, params string[] shapes)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { Vector3.zero, Vector3.right * 0.1f, Vector3.up * 0.1f };
            mesh.triangles = new[] { 0, 1, 2 };
            Vector3[] delta = { Vector3.forward * 0.01f, Vector3.forward * 0.01f, Vector3.forward * 0.01f };
            foreach (string shape in shapes)
            {
                mesh.AddBlendShapeFrame(shape, 100f, delta, null, null);
            }

            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, Folder + "/" + name + ".asset");
            return mesh;
        }

        /// <summary>生成車両のルートから rendererPath にある SkinnedMeshRenderer の、シェイプキー shape のバインド。</summary>
        public static EditorCurveBinding TrackShape(string rendererPath, string shape)
        {
            return EditorCurveBinding.FloatCurve(rendererPath, typeof(SkinnedMeshRenderer), "blendShape." + shape);
        }

        /// <summary>
        /// 履帯のクリップの代わり（手で作ったクリップ）。各バインドを、0 秒から length 秒（位相 0 から 1）で <see cref="TrackBaseWeight"/> から
        /// <see cref="TrackBaseWeight"/> + <see cref="TrackSpanWeight"/> へ直線で動かす、ループのクリップ。
        /// </summary>
        public AnimationClip CreateTrackClip(string name, float length, params EditorCurveBinding[] bindings)
        {
            var clip = new AnimationClip { name = name };
            foreach (EditorCurveBinding binding in bindings)
            {
                AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Linear(0f, TrackBaseWeight, length, TrackBaseWeight + TrackSpanWeight));
            }

            AnimationClipSettings clipSettings = AnimationUtility.GetAnimationClipSettings(clip);
            clipSettings.loopTime = true;
            AnimationUtility.SetAnimationClipSettings(clip, clipSettings);
            AssetDatabase.CreateAsset(clip, Folder + "/" + name + ".anim");
            return clip;
        }

        /// <summary>
        /// 空の GameObject 1 つの Prefab（演出の Prefab の代わり）。withSound なら、子の Sound に Play On Awake の 3D の AudioSource を置く（着弾音などの代わり）。
        /// edit で、保存の前にルートを変えられる。
        /// </summary>
        public GameObject CreateEffectPrefab(string name, bool withSound = false, Action<Transform> edit = null)
        {
            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                GameObject root = Node(preview, name, null, Vector3.zero);
                if (withSound)
                {
                    AudioSource sound = Node(preview, "Sound", root.transform, Vector3.zero).AddComponent<AudioSource>();
                    sound.playOnAwake = true;
                    sound.spatialBlend = 1f;
                }

                edit?.Invoke(root.transform);
                GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, Folder + "/" + name + ".prefab");
                Object.DestroyImmediate(root);
                return prefab;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        private static GameObject Node(Scene scene, string name, Transform parent, Vector3 position)
        {
            GameObject node = ObjectFactory.CreateGameObject(scene, HideFlags.None, name);
            node.transform.SetParent(parent, false);
            node.transform.localPosition = position;
            return node;
        }

        private static GameObject Primitive(Scene scene, PrimitiveType type, string name, Transform parent, Vector3 position, Vector3 scale)
        {
            GameObject primitive = ObjectFactory.CreatePrimitive(type);
            SceneManager.MoveGameObjectToScene(primitive, scene);
            primitive.name = name;
            Object.DestroyImmediate(primitive.GetComponent<Collider>());
            primitive.transform.SetParent(parent, false);
            primitive.transform.localPosition = position;
            primitive.transform.localScale = scale;
            return primitive;
        }

        private static void Wheel(Scene scene, Transform parent, Vector3 position)
        {
            GameObject wheel = Primitive(scene, PrimitiveType.Cylinder, "Wheel", parent, position, new Vector3(WheelRadius * 2f, 0.15f, WheelRadius * 2f));
            wheel.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
        }

        /// <summary>モデルの対応を全部埋めた設定。軽い車両の値にして、テストの時間内に動きが見えるようにする。</summary>
        public YakimaTankSetupSettingsV0_8 CreateSettings(GameObject model, string name = "Settings")
        {
            var settings = ScriptableObject.CreateInstance<YakimaTankSetupSettingsV0_8>();
            settings.modelPrefab = model;
            settings.body = model.transform.Find("Hull");
            settings.leftWheels = Children(model.transform.Find("Left"));
            settings.rightWheels = Children(model.transform.Find("Right"));
            settings.turrets = Turret(model.transform.Find(TurretPath), model.transform.Find(BarrelPath));
            settings.outputPrefabPath = OutputPath;
            AssetDatabase.CreateAsset(settings, Folder + "/" + name + ".asset");
            return settings;
        }

        /// <summary><see cref="CreateBoneWheelModel"/> の対応を全部埋めた設定。半径は 0（自動）のまま。</summary>
        public YakimaTankSetupSettingsV0_8 CreateBoneWheelSettings(GameObject model, string name = "BoneSettings")
        {
            Transform[] RoadWheels(string parent) => System.Array.FindAll(Children(model.transform.Find(parent)), wheel => wheel.name.StartsWith("Wheel."));

            var settings = ScriptableObject.CreateInstance<YakimaTankSetupSettingsV0_8>();
            settings.modelPrefab = model;
            settings.body = model.transform.Find("Hull");
            settings.leftWheels = RoadWheels(LeftWheelsRootPath);
            settings.rightWheels = RoadWheels(RightWheelsRootPath);
            settings.turrets = Turret(model.transform.Find(TurretPath), model.transform.Find(BarrelPath));
            settings.outputPrefabPath = OutputPath;
            AssetDatabase.CreateAsset(settings, Folder + "/" + name + ".asset");
            return settings;
        }

        /// <summary>砲塔 1 組（砲口は空）の砲塔のリスト。</summary>
        public static YakimaTankTurretEntry[] Turret(Transform turret, Transform barrel)
        {
            return new[] { new YakimaTankTurretEntry { turret = turret, barrel = barrel } };
        }

        /// <summary>版 7 で足した演出の 25 項目（基本演出 SPEC 第 2 節）。</summary>
        public static readonly string[] AddedEffectsInVersion7 =
        {
            "animateRoadWheels", "leftExtraWheels", "rightExtraWheels", "leftWheelAxis", "rightWheelAxis", "invertLeftWheels", "invertRightWheels",
            "engineLoopClip", "engineFullLoadSpeed", "engineIdlePitch", "engineFullPitch", "engineIdleVolume", "engineFullVolume", "engineResponseSeconds",
            "fireClip", "muzzleFlashPrefab", "impactEffectPrefab", "destroyedEffectPrefab", "destroyedBurstPrefab",
            "leftTrackTarget", "rightTrackTarget", "leftTrackClip", "rightTrackClip", "leftTrackCycleMeters", "rightTrackCycleMeters"
        };

        /// <summary>版 7 で足した車両構成の 4 項目（FX-STR-01）。</summary>
        public static readonly string[] AddedStructureInVersion7 = { "driveType", "turrets", "seatRoles", "armorZones" };

        /// <summary>版ごとに足した項目（添字が版）。版を上げたら、足した項目をここに足す。</summary>
        public static readonly string[][] AddedInVersion =
        {
            new string[0],
            new string[0],
            new[] { "seatOffset", "gripThreshold", "maxTwistAngle", "maxPushDistance", "reverseThreshold", "deadzone" },
            new[] { "sendInterval", "maxExtrapolation" },
            new[] { "contactStopRate", "contactPushStrength", "contactMaxPushAcceleration" },
            new[] { "turretTurnRate", "gunTurnRate", "gunPitchMin", "gunPitchMax", "shellSpeed", "shellGravity", "shellLifetime", "reloadTime" },
            new[] { "maxHealth", "damage", "respawnDelay" },
            AddedEffectsInVersion7.Concat(AddedStructureInVersion7).ToArray(),
            new string[0] // 版8は項目を足さず、型を替えて移行専用の turret・barrel を廃止した
        };

        /// <summary>保存した設定のアセットから added の行を消し、版の番号を書き換えて、読み直す。</summary>
        public static YakimaTankSetupSettingsV0_8 ReloadAsVersion(YakimaTankSetupSettingsV0_8 settings, int version, params string[] added)
        {
            string path = Save(settings);
            RewriteAsVersion(path, version, added);
            return Reload(settings);
        }

        /// <summary>設定のアセットのファイルだけを書き換える（読み直さない）。</summary>
        public static void RewriteAsVersion(string path, int version, params string[] added)
        {
            string[] original = File.ReadAllLines(path);
            Assert.That(added.Where(name => !original.Any(line => IsField(line, name))), Is.Empty, "消す行が保存したアセットにない（判定にならない）");
            string[] lines = original
                .Where(line => !added.Any(name => IsField(line, name)))
                .Select(line => IsField(line, "schemaVersion") ? "  schemaVersion: " + version : line)
                .ToArray();
            File.WriteAllLines(path, lines);
        }

        /// <summary>利用者が保存したときと同じく、設定のアセットを書き出す。</summary>
        public static string Save(YakimaTankSetupSettingsV0_8 settings)
        {
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
            return AssetDatabase.GetAssetPath(settings);
        }

        /// <summary>メモリの設定を捨て、ファイルから読み直す（保存はしない）。</summary>
        public static YakimaTankSetupSettingsV0_8 Reload(YakimaTankSetupSettingsV0_8 settings)
        {
            string path = AssetDatabase.GetAssetPath(settings);
            Resources.UnloadAsset(settings);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(path);
        }

        /// <summary>設定のアセットの、その項目の行か（配列の要素の中の行は含めない）。</summary>
        public static bool IsField(string line, string name)
        {
            return line.StartsWith("  " + name + ":");
        }

        public static Transform[] Children(Transform parent)
        {
            return Enumerable.Range(0, parent.childCount).Select(parent.GetChild).ToArray();
        }

        /// <summary>保存したモデルを開いて変え、保存し直す。中のオブジェクトを保つので、モデルの中を指す設定の参照はそのまま使える。</summary>
        public static GameObject EditModel(GameObject model, Action<Transform> edit)
        {
            string path = AssetDatabase.GetAssetPath(model);
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            try
            {
                edit(contents.transform);
                PrefabUtility.SaveAsPrefabAsset(contents, path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }

            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }

        /// <summary>転輪の円柱（<see cref="Wheel"/>）の半径を変える。</summary>
        public static void ResizeWheel(Transform wheel, float radius)
        {
            wheel.localScale = new Vector3(radius * 2f, wheel.localScale.y, radius * 2f);
        }

        /// <summary>
        /// 開いているシーンを空のシーン 1 つに置き換える。追加で開くと、Test Runner が開いた無題のシーンがあるときに失敗する。
        /// 利用者のシーンは Test Runner が実行の後に開き直す。
        /// </summary>
        public static Scene OpenEmptyScene()
        {
            return EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        /// <summary>
        /// 積まれた delayCall が走るまで待つ。UdonSharp は部品を足した後の処理を delayCall で行い、
        /// その前に一時のフォルダを消すと、消えたオブジェクトに触れて例外のログを出す。
        /// </summary>
        public static IEnumerator WaitForDelayCalls()
        {
            bool done = false;
            EditorApplication.delayCall += () => done = true;
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (!done && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }
        }

        public static string Hash(string assetPath)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(assetPath)));
            }
        }

        /// <summary>
        /// テストごとのフォルダだけを消す。共通のフォルダはテストごとに消さない。消した直後に作り直すと、
        /// Windows で消える途中のフォルダに書けず、.meta の書き込みに失敗することがあった。
        /// </summary>
        public void Dispose()
        {
            // 生成の記録は Library にあり、設定アセットを消しても残る。
            foreach (string guid in AssetDatabase.FindAssets("t:" + nameof(YakimaTankSetupSettingsV0_8), new[] { Folder }))
            {
                if (File.Exists(YakimaTankOutputRecord.PathFor(guid)))
                {
                    File.Delete(YakimaTankOutputRecord.PathFor(guid));
                }
            }

            AssetDatabase.DeleteAsset(Folder);
        }

        /// <summary>空になった共通のフォルダを消す。実行の終わりに 1 回だけ呼ぶ。</summary>
        public static void DeleteRootIfEmpty()
        {
            if (AssetDatabase.IsValidFolder(Root) && AssetDatabase.FindAssets(string.Empty, new[] { Root }).Length == 0)
            {
                AssetDatabase.DeleteAsset(Root);
            }
        }
    }
}
