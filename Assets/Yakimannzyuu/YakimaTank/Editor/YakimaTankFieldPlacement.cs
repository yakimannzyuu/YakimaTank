using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor
{
    public sealed class FieldPlacementResult
    {
        public bool Succeeded;
        public string Error;

        /// <summary>この呼び出しでフィールドを作った（false なら前からあったフィールドをそのまま使った）。</summary>
        public bool Created;

        public GameObject Field;

        /// <summary>フィールドの座標の原点（床の上面の中央）と向き（ワールド）。</summary>
        public Vector3 Origin;

        public Quaternion Rotation = Quaternion.identity;
        public readonly List<string> Changes = new List<string>();

        /// <summary>手で変えた所や、フィールドの場所にある物など、自動で直さずに止めた理由。</summary>
        public readonly List<string> Conflicts = new List<string>();
    }

    /// <summary>
    /// 6 台対戦フィールド（#6 F1）を、管理用のルートの下の専用のルートに作る。形は <see cref="YakimaTankFieldLayout"/> の箱で、
    /// 見た目と当たり判定は同じ箱（組み込みの Cube）にする。置き場所は最初の Spawn から決める（Spawn の右がフィールドの +X、前が +Z）。
    /// 2 回目以降は作り直さない。配置と違う所（手で変えた所）や、フィールドの場所にある物を見つけたら、何も変えずに止める。
    /// 作る前にすべてを確かめるので、止めたときに作りかけの物は残らない。シーンの保存は呼び出し側が行う。
    /// </summary>
    public static class YakimaTankFieldPlacement
    {
        public const string FieldName = "YakimaTankField";

        /// <summary>
        /// フィールドの場所にある物を探す空間の、床の上面からの下端（m）。既存の床（Spawn の高さ。フィールドの床の 2 cm 下）を拾わない。
        /// </summary>
        internal const float Clearance = 0.05f;

        /// <summary>箱の置き場所に重なる物を探すとき、箱を内側へ縮める幅（m）。辺が触れるだけのものは数えない。</summary>
        private const float OverlapInset = 0.01f;

        private const int OverlapBuffer = 256;
        private const string UndoName = "YakimaTank のフィールド";

        public static FieldPlacementResult Ensure(Scene scene)
        {
            return Ensure(scene, YakimaTankFieldLayout.CreateDefault());
        }

        internal static FieldPlacementResult Ensure(Scene scene, YakimaTankFieldLayout layout)
        {
            var result = new FieldPlacementResult();
            if (!scene.IsValid() || !scene.isLoaded)
            {
                result.Error = "シーンが読み込まれていません。";
                return result;
            }

            List<string> problems = layout.Validate();
            if (problems.Count > 0)
            {
                result.Error = "フィールドの配置の確かめで問題が出たので、何も作っていません: " + string.Join(" / ", problems);
                return result;
            }

            if (!TryGetPose(scene, out result.Origin, out result.Rotation, out string error))
            {
                result.Error = error;
                return result;
            }

            List<GameObject> roots = scene.GetRootGameObjects().Where(g => g.name == YakimaTankScenePlacement.RootName).ToList();
            if (roots.Count > 1)
            {
                result.Conflicts.Add($"管理用のルート {YakimaTankScenePlacement.RootName} が {roots.Count} 個あります。1 つにしてください。");
            }

            Transform managed = roots.FirstOrDefault()?.transform;
            List<Transform> fields = managed == null ? new List<Transform>() : managed.Cast<Transform>().Where(t => t.name == FieldName).ToList();
            if (fields.Count > 1)
            {
                result.Conflicts.Add($"フィールド {FieldName} が {fields.Count} 個あります。");
            }

            if (managed != null && !IsOne(managed.lossyScale))
            {
                result.Conflicts.Add($"管理用のルートの大きさ {managed.lossyScale} が 1 倍ではありません。");
            }

            Transform field = fields.FirstOrDefault();
            if (result.Conflicts.Count == 0)
            {
                if (field != null)
                {
                    result.Conflicts.AddRange(Compare(field, layout, result.Origin, result.Rotation));
                }

                result.Conflicts.AddRange(FindOccupants(scene, managed, field, layout, result.Origin, result.Rotation));
            }

            if (result.Conflicts.Count > 0)
            {
                result.Error = "フィールドが自動の管理と食い違っています。変えずに止めました。" +
                               $"配置の定数を直したときは、{YakimaTankScenePlacement.RootName}/{FieldName} を消してから更新すると作り直します。";
                return result;
            }

            if (field != null)
            {
                result.Field = field.gameObject;
                result.Changes.Add("変更なし（配置どおりのフィールドがある）");
                result.Succeeded = true;
                return result;
            }

            result.Field = Build(scene, managed, layout, result.Origin, result.Rotation, result.Changes);
            result.Created = true;
            result.Succeeded = true;
            return result;
        }

        /// <summary>
        /// フィールドの座標の原点と向き。最初の Spawn（なければ記述子）の右へ <see cref="YakimaTankFieldLayout.SpawnDistance"/>、
        /// 上へ <see cref="YakimaTankFieldLayout.FloorLift"/> の所が原点で、Spawn の水平な前方がフィールドの +Z。
        /// </summary>
        public static bool TryGetPose(Scene scene, out Vector3 origin, out Quaternion rotation, out string error)
        {
            origin = Vector3.zero;
            rotation = Quaternion.identity;
            if (!YakimaTankScenePlacement.TryGetSpawn(scene, out Vector3 spawn, out Vector3 forward, out error))
            {
                return false;
            }

            rotation = Quaternion.LookRotation(forward, Vector3.up);
            origin = spawn + rotation * new Vector3(YakimaTankFieldLayout.SpawnDistance, YakimaTankFieldLayout.FloorLift, 0f);
            return true;
        }

        /// <summary>今のフィールドと配置の違い。空なら配置どおり。</summary>
        internal static List<string> Compare(Transform field, YakimaTankFieldLayout layout, Vector3 origin, Quaternion rotation)
        {
            var conflicts = new List<string>();
            if (Vector3.Distance(field.position, origin) > YakimaTankScenePlacement.PositionTolerance ||
                Quaternion.Angle(field.rotation, rotation) > YakimaTankScenePlacement.AngleTolerance)
            {
                conflicts.Add($"{FieldName} の位置 {field.position} か向き {field.eulerAngles} が、最初の Spawn から決まる位置 {origin}・向き {rotation.eulerAngles} と違います。");
            }

            if (!IsOne(field.lossyScale))
            {
                conflicts.Add($"{FieldName} の大きさ {field.lossyScale} が 1 倍ではありません。");
            }

            if (!field.gameObject.activeSelf || field.GetComponents<Component>().Length != 1)
            {
                conflicts.Add($"{FieldName} が非表示になっているか、コンポーネントが足されています。");
            }

            Dictionary<string, YakimaTankFieldPiece> expected = layout.Pieces.ToDictionary(p => p.Name);
            var seen = new HashSet<string>();
            foreach (Transform child in field)
            {
                if (!expected.TryGetValue(child.name, out YakimaTankFieldPiece piece))
                {
                    conflicts.Add($"{child.name} は、フィールドの配置にない物です。");
                }
                else if (!seen.Add(child.name))
                {
                    conflicts.Add($"{child.name} が 2 個以上あります。");
                }
                else
                {
                    ComparePiece(child, piece, conflicts);
                }
            }

            conflicts.AddRange(expected.Keys.Where(name => !seen.Contains(name)).Select(name => $"{name} がありません。"));
            return conflicts;
        }

        private static void ComparePiece(Transform child, YakimaTankFieldPiece piece, List<string> conflicts)
        {
            string name = child.name;
            if ((child.localPosition - piece.Center).sqrMagnitude > Square(YakimaTankScenePlacement.PositionTolerance) ||
                Quaternion.Angle(child.localRotation, piece.Rotation) > YakimaTankScenePlacement.AngleTolerance ||
                (child.localScale - piece.Size).sqrMagnitude > Square(YakimaTankScenePlacement.PositionTolerance))
            {
                conflicts.Add($"{name} の位置・向き・大きさが配置と違います（位置 {child.localPosition}、配置は {piece.Center}）。");
            }

            if (!child.gameObject.activeSelf || child.gameObject.layer != 0 || child.childCount > 0)
            {
                conflicts.Add($"{name} が非表示か、レイヤーが Default でないか、子があります。");
            }

            var filter = child.GetComponent<MeshFilter>();
            var renderer = child.GetComponent<MeshRenderer>();
            var box = child.GetComponent<BoxCollider>();
            if (child.GetComponents<Component>().Length != 4 || filter == null || renderer == null || box == null)
            {
                conflicts.Add($"{name} のコンポーネントが、箱（MeshFilter・MeshRenderer・BoxCollider）と違います。");
                return;
            }

            if (filter.sharedMesh != CubeMesh())
            {
                conflicts.Add($"{name} の形が Cube ではありません。");
            }

            if (!renderer.enabled || renderer.sharedMaterials.Length != 1 || renderer.sharedMaterial != DefaultMaterial())
            {
                conflicts.Add($"{name} の見た目（材質）が変わっています。");
            }

            if (!box.enabled || box.isTrigger || box.center != Vector3.zero || box.size != Vector3.one || box.sharedMaterial != null)
            {
                conflicts.Add($"{name} の当たり判定が、見た目の箱と違います。");
            }
        }

        /// <summary>
        /// フィールドの場所にある物。管理の外の当たり判定は、床の上の空間のどこにあっても止める（通路や歩く道をふさぎ、管理の外は動かさない）。
        /// 管理の物（車両やパネル）は、徒歩の通路などにあってよいが、床より上の箱の置き場所と重なれば止める。
        /// </summary>
        private static List<string> FindOccupants(Scene scene, Transform managed, Transform field, YakimaTankFieldLayout layout, Vector3 origin, Quaternion rotation)
        {
            var conflicts = new List<string>();
            Physics.SyncTransforms();
            PhysicsScene physics = scene.GetPhysicsScene();

            Rect floor = layout.FloorArea;
            float top = layout.Pieces.Max(p => p.Bounds.max.y);
            Vector3 center = origin + rotation * new Vector3(floor.center.x, (Clearance + top) * 0.5f, floor.center.y);
            var half = new Vector3(floor.width, top - Clearance, floor.height) * 0.5f;
            foreach (Collider hit in Overlap(physics, scene, center, half, rotation).Where(hit => !IsUnder(hit, managed)))
            {
                conflicts.Add($"管理の外の {Describe(hit)} が、フィールドの床の上にあります。");
            }

            foreach (YakimaTankFieldPiece piece in layout.Pieces.Where(p => p.Kind != YakimaTankFieldPieceKind.Floor))
            {
                // 坂の板は床の下へ潜るので、床より上の部分（軸平行の範囲）だけを見る。
                Bounds bounds = piece.Bounds;
                float bottom = Mathf.Max(bounds.min.y, Clearance);
                if (bounds.max.y <= bottom)
                {
                    continue;
                }

                Vector3 pieceCenter = origin + rotation * new Vector3(bounds.center.x, (bottom + bounds.max.y) * 0.5f, bounds.center.z);
                Vector3 pieceHalf = Vector3.Max(new Vector3(bounds.extents.x, (bounds.max.y - bottom) * 0.5f, bounds.extents.z) - Vector3.one * OverlapInset, Vector3.zero);
                foreach (Collider hit in Overlap(physics, scene, pieceCenter, pieceHalf, rotation).Where(hit => IsUnder(hit, managed) && !IsUnder(hit, field)))
                {
                    conflicts.Add($"{Describe(hit)} が、{piece.Name} の置き場所と重なっています。");
                }
            }

            return conflicts;
        }

        private static IEnumerable<Collider> Overlap(PhysicsScene physics, Scene scene, Vector3 center, Vector3 half, Quaternion orientation)
        {
            var hits = new Collider[OverlapBuffer];
            int count = physics.OverlapBox(center, half, hits, orientation, Physics.AllLayers, QueryTriggerInteraction.Ignore);
            return hits.Take(count).Where(hit => hit.gameObject.scene == scene);
        }

        private static GameObject Build(Scene scene, Transform managed, YakimaTankFieldLayout layout, Vector3 origin, Quaternion rotation, List<string> changes)
        {
            GameObject createdManaged = null;
            GameObject field = null;
            try
            {
                if (managed == null)
                {
                    createdManaged = YakimaTankSetupService.CreateInScene(scene, YakimaTankScenePlacement.RootName);
                    managed = createdManaged.transform;
                }

                field = YakimaTankSetupService.CreateInScene(scene, FieldName);
                field.transform.SetParent(managed, false);
                field.transform.SetPositionAndRotation(origin, rotation);
                Mesh mesh = CubeMesh();
                Material material = DefaultMaterial();
                foreach (YakimaTankFieldPiece piece in layout.Pieces)
                {
                    var cube = new GameObject(piece.Name, typeof(MeshFilter), typeof(MeshRenderer), typeof(BoxCollider));
                    cube.transform.SetParent(field.transform, false);
                    cube.transform.localPosition = piece.Center;
                    cube.transform.localRotation = piece.Rotation;
                    cube.transform.localScale = piece.Size;
                    cube.GetComponent<MeshFilter>().sharedMesh = mesh;
                    cube.GetComponent<MeshRenderer>().sharedMaterial = material;
                    var box = cube.GetComponent<BoxCollider>();
                    box.center = Vector3.zero;
                    box.size = Vector3.one;
                    GameObjectUtility.SetStaticEditorFlags(cube, StaticEditorFlags.BatchingStatic);
                }
            }
            catch
            {
                // 作りかけを残さない。
                if (field != null)
                {
                    Object.DestroyImmediate(field);
                }

                if (createdManaged != null)
                {
                    Object.DestroyImmediate(createdManaged);
                }

                throw;
            }

            Undo.RegisterCreatedObjectUndo(createdManaged != null ? createdManaged : field, UndoName);
            EditorSceneManager.MarkSceneDirty(scene);
            if (createdManaged != null)
            {
                changes.Add("管理用のルートを作った: " + YakimaTankScenePlacement.RootName);
            }

            changes.Add($"フィールドを作った: {YakimaTankScenePlacement.RootName}/{FieldName}（箱 {layout.Pieces.Count} 個）");
            return field;
        }

        internal static Mesh CubeMesh()
        {
            return Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        }

        internal static Material DefaultMaterial()
        {
            return AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat");
        }

        private static bool IsUnder(Collider hit, Transform root)
        {
            return root != null && hit.transform.IsChildOf(root);
        }

        private static bool IsOne(Vector3 scale)
        {
            return (scale - Vector3.one).sqrMagnitude <= Square(YakimaTankScenePlacement.PositionTolerance);
        }

        private static float Square(float value)
        {
            return value * value;
        }

        private static string Describe(Collider hit)
        {
            return YakimaTankModelPaths.GetPath(hit.transform, null);
        }
    }
}
