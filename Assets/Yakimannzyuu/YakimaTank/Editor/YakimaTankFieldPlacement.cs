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
        public const string OriginName = "YakimaTankFieldOrigin";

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

            if (Surface(YakimaTankFieldPieceKind.Ramp) == null || Surface(YakimaTankFieldPieceKind.Wall) == null)
            {
                result.Error = "壁または坂のマテリアルが見つかりません。";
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
            bool upgrade = false;
            bool recolor = false;
            if (result.Conflicts.Count == 0)
            {
                if (field != null)
                {
                    var differences = Compare(field, layout, result.Origin, result.Rotation);
                    upgrade = differences.Count > 0 && layout.Marks.Count > 0 &&
                              Compare(field, YakimaTankFieldLayout.CreateLegacy(), result.Origin, result.Rotation).Count == 0;
                    recolor = differences.Count > 0 && layout.Marks.Count > 0 &&
                              Compare(field, layout, result.Origin, result.Rotation, true).Count == 0;
                    if (!upgrade && !recolor) result.Conflicts.AddRange(differences);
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
                if (upgrade)
                {
                    AddTrialArea(field, layout);
                    result.Changes.Add("東壁に出入口を設け、試走区画を追加した");
                }
                if (upgrade || recolor)
                {
                    foreach (var piece in layout.Pieces)
                    {
                        var renderer = field.Find(piece.Name).GetComponent<MeshRenderer>();
                        Material expected = Surface(piece.Kind);
                        if (renderer.sharedMaterial == expected) continue;
                        Undo.RecordObject(renderer, UndoName);
                        renderer.sharedMaterial = expected;
                    }
                    EditorSceneManager.MarkSceneDirty(scene);
                    result.Changes.Add("壁と坂にグレーの材質を設定した");
                }
                else result.Changes.Add("変更なし（配置どおりのフィールドがある）");
                result.Succeeded = true;
                return result;
            }

            result.Field = Build(scene, managed, layout, result.Origin, result.Rotation, result.Changes);
            result.Created = true;
            result.Succeeded = true;
            return result;
        }

        /// <summary>
        /// フィールドの座標の原点と向き。専用の基準点がない場合は最初の Spawn（なければ記述子）の右へ <see cref="YakimaTankFieldLayout.SpawnDistance"/>、
        /// 上へ <see cref="YakimaTankFieldLayout.FloorLift"/> の所が原点で、Spawn の水平な前方がフィールドの +Z。
        /// </summary>
        public static bool TryGetPose(Scene scene, out Vector3 origin, out Quaternion rotation, out string error)
        {
            origin = Vector3.zero;
            rotation = Quaternion.identity;
            // プレイヤーの Spawn を展望台へ移すシーンでは、旧フィールドの床面と向きを固定する。
            var anchors = scene.GetRootGameObjects().Where(g => g.name == YakimaTankScenePlacement.RootName)
                .SelectMany(g => g.transform.Cast<Transform>()).Where(t => t.name == OriginName).ToArray();
            if (anchors.Length > 0)
            {
                if (anchors.Length != 1 || !IsOne(anchors[0].lossyScale) || anchors[0].up != Vector3.up)
                {
                    error = $"{OriginName} は水平で等倍の基準点を1個だけ置いてください。";
                    return false;
                }
                origin = anchors[0].position;
                rotation = anchors[0].rotation;
                error = null;
                return true;
            }

            if (!YakimaTankScenePlacement.TryGetSpawn(scene, out Vector3 spawn, out Vector3 forward, out error))
            {
                return false;
            }

            rotation = Quaternion.LookRotation(forward, Vector3.up);
            origin = spawn + rotation * new Vector3(YakimaTankFieldLayout.SpawnDistance, YakimaTankFieldLayout.FloorLift, 0f);
            return true;
        }

        /// <summary>今のフィールドと配置の違い。空なら配置どおり。</summary>
        internal static List<string> Compare(Transform field, YakimaTankFieldLayout layout, Vector3 origin, Quaternion rotation, bool plain = false)
        {
            var conflicts = new List<string>();
            if (Vector3.Distance(field.position, origin) > YakimaTankScenePlacement.PositionTolerance ||
                Quaternion.Angle(field.rotation, rotation) > YakimaTankScenePlacement.AngleTolerance)
            {
                conflicts.Add($"{FieldName} の位置 {field.position} か向き {field.eulerAngles} が、基準点または最初の Spawn から決まる位置 {origin}・向き {rotation.eulerAngles} と違います。");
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
            var marks = layout.Marks.ToDictionary(m => m.Name);
            var seen = new HashSet<string>();
            foreach (Transform child in field)
            {
                if (marks.TryGetValue(child.name, out var mark))
                {
                    if (!seen.Add(child.name) || !Matches(child, mark))
                        conflicts.Add(child.name + " の目印が変更されたか重複しています。");
                }
                else if (!expected.TryGetValue(child.name, out YakimaTankFieldPiece piece))
                {
                    conflicts.Add($"{child.name} は、フィールドの配置にない物です。");
                }
                else if (!seen.Add(child.name))
                {
                    conflicts.Add($"{child.name} が 2 個以上あります。");
                }
                else
                {
                    ComparePiece(child, piece, conflicts, plain || layout.Marks.Count == 0);
                }
            }

            conflicts.AddRange(expected.Keys.Concat(marks.Keys).Where(name => !seen.Contains(name)).Select(name => $"{name} がありません。"));
            return conflicts;
        }

        private static void ComparePiece(Transform child, YakimaTankFieldPiece piece, List<string> conflicts, bool plain)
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

            if (!renderer.enabled || renderer.sharedMaterials.Length != 1 || renderer.sharedMaterial != (plain ? DefaultMaterial() : Surface(piece.Kind)))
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

            float top = layout.Pieces.Max(p => p.Bounds.max.y);
            foreach (var floor in layout.Pieces.Where(p => p.Kind == YakimaTankFieldPieceKind.Floor))
            {
                Rect area = floor.Footprint;
                Vector3 center = origin + rotation * new Vector3(area.center.x, (Clearance + top) * 0.5f, area.center.y);
                var half = new Vector3(area.width, top - Clearance, area.height) * 0.5f;
                foreach (Collider hit in Overlap(physics, scene, center, half, rotation).Where(hit => !IsUnder(hit, managed)))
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
                foreach (Collider hit in Overlap(physics, scene, pieceCenter, pieceHalf, rotation).Where(hit => !IsUnder(hit, field)))
                {
                    conflicts.Add($"{Describe(hit)} が、{piece.Name} の置き場所と重なっています。");
                }
            }

            return conflicts;
        }

        private static IEnumerable<Collider> Overlap(PhysicsScene physics, Scene scene, Vector3 center, Vector3 half, Quaternion orientation)
        {
            var hits = new Collider[OverlapBuffer];
            int count;
            while ((count = physics.OverlapBox(center, half, hits, orientation, Physics.AllLayers, QueryTriggerInteraction.Ignore)) == hits.Length)
                hits = new Collider[hits.Length * 2];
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
                Populate(field, layout, null);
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

        private static void AddTrialArea(Transform field, YakimaTankFieldLayout layout)
        {
            // 新規の箱と線をすべて作れるまで、既存の東壁と子には触れない。
            var staging = YakimaTankSetupService.CreateInScene(field.gameObject.scene, "TrialStaging");
            try
            {
                Populate(staging, layout, field);
                Transform wall = field.Find("Wall_East");
                Undo.RecordObject(wall, UndoName);
                wall.localScale = layout.Piece("Wall_East").Size;
                foreach (Transform child in staging.transform.Cast<Transform>().ToArray())
                {
                    child.SetParent(field, false);
                    Undo.RegisterCreatedObjectUndo(child.gameObject, UndoName);
                }
                EditorSceneManager.MarkSceneDirty(field.gameObject.scene);
            }
            finally
            {
                Object.DestroyImmediate(staging);
            }
        }

        private static Material LineMaterial() => AssetDatabase.GetBuiltinExtraResource<Material>("Default-Line.mat");

        private static bool Matches(Transform child, YakimaTankFieldLayout.Mark mark)
        {
            var line = child.GetComponent<LineRenderer>();
            if (line == null || !line.enabled || !child.gameObject.activeSelf || child.childCount != 0 ||
                child.gameObject.layer != 0 || child.GetComponents<Component>().Length != 2 ||
                child.localPosition != Vector3.zero || child.localScale != Vector3.one ||
                child.localRotation != MarkRotation(mark) || line.useWorldSpace || line.loop != mark.Loop ||
                line.alignment != (mark.Upright ? LineAlignment.View : LineAlignment.TransformZ) ||
                line.sharedMaterial == null || line.sharedMaterial != LineMaterial() || line.positionCount != mark.Points.Length ||
                line.startColor != mark.Color || line.endColor != mark.Color ||
                line.startWidth != mark.Width || line.endWidth != mark.Width) return false;
            for (int i = 0; i < mark.Points.Length; i++)
                if (line.GetPosition(i) != Quaternion.Inverse(child.localRotation) * mark.Points[i]) return false;
            return true;
        }

        private static Quaternion MarkRotation(YakimaTankFieldLayout.Mark mark) =>
            mark.Upright ? Quaternion.identity : Quaternion.Euler(90, 0, 0);

        private static void Populate(GameObject field, YakimaTankFieldLayout layout, Transform existing)
        {
            Mesh mesh = CubeMesh();
            bool plain = layout.Marks.Count == 0;
            foreach (YakimaTankFieldPiece piece in layout.Pieces.Where(p => existing == null || existing.Find(p.Name) == null))
            {
                var cube = new GameObject(piece.Name, typeof(MeshFilter), typeof(MeshRenderer), typeof(BoxCollider));
                cube.transform.SetParent(field.transform, false);
                cube.transform.localPosition = piece.Center;
                cube.transform.localRotation = piece.Rotation;
                cube.transform.localScale = piece.Size;
                cube.GetComponent<MeshFilter>().sharedMesh = mesh;
                cube.GetComponent<MeshRenderer>().sharedMaterial = plain ? DefaultMaterial() : Surface(piece.Kind);
                var box = cube.GetComponent<BoxCollider>();
                box.center = Vector3.zero;
                box.size = Vector3.one;
                GameObjectUtility.SetStaticEditorFlags(cube, StaticEditorFlags.BatchingStatic);
            }
            foreach (var mark in layout.Marks)
            {
                var line = new GameObject(mark.Name, typeof(LineRenderer)).GetComponent<LineRenderer>();
                line.transform.SetParent(field.transform, false);
                line.transform.localRotation = MarkRotation(mark);
                line.useWorldSpace = false;
                line.alignment = mark.Upright ? LineAlignment.View : LineAlignment.TransformZ;
                line.sharedMaterial = LineMaterial();
                line.startColor = line.endColor = mark.Color;
                line.startWidth = line.endWidth = mark.Width;
                line.loop = mark.Loop;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.positionCount = mark.Points.Length;
                var inverse = Quaternion.Inverse(line.transform.localRotation);
                line.SetPositions(mark.Points.Select(p => inverse * p).ToArray());
            }
        }

        internal static Mesh CubeMesh()
        {
            return Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        }

        private static Material Surface(YakimaTankFieldPieceKind kind)
        {
            if (kind == YakimaTankFieldPieceKind.Floor) return DefaultMaterial();
            bool slope = kind == YakimaTankFieldPieceKind.Ramp || kind == YakimaTankFieldPieceKind.Plateau;
            string folder = System.IO.Path.GetDirectoryName(YakimaTankDebugPanelPlacement.PrefabPath);
            string file = slope ? "YakimaTankFieldSlope.mat" : "YakimaTankFieldWall.mat";
            return AssetDatabase.LoadAssetAtPath<Material>($"{folder}/{file}");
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
