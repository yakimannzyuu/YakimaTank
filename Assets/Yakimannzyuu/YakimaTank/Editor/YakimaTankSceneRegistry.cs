using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UdonSharp;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDKBase;
using VRC.SDKBase.Editor.BuildPipeline;
using VRC.SDKBase.Network;
using VRC.Udon;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>車両 1 台の開始姿勢の状態。</summary>
    internal enum YakimaTankSpawnPoseState
    {
        Recorded,
        Missing,

        /// <summary>記録した後に車体が動いたか、記録が書き換わった。</summary>
        Moved,

        /// <summary>同期が自分の車体を指していない。どの車体の位置か決まらないので、一覧の更新では記録しない。</summary>
        WrongBody
    }

    /// <summary>車両 1 台の開始姿勢を調べた結果。位置と向きは、調べたときの車体のもの。</summary>
    internal sealed class YakimaTankSpawnPoseStatus
    {
        public YakimaTankVehicleSync Sync;

        /// <summary>同期が指している車体。自分の車体でないことがある。</summary>
        public YakimaTankVehicle Vehicle;
        public YakimaTankSpawnPoseState State;
        public string Path;
        public Vector3 Position;
        public Quaternion Rotation;

        /// <summary>調べたときの、開始姿勢の記録。</summary>
        public (bool Has, Vector3 Position, Quaternion Rotation) Recorded;

        /// <summary>ビルドを止める理由。なければ null。</summary>
        public string Problem;
    }

    /// <summary>
    /// シーンの車両の一覧（<see cref="YakimaTankVehicleRegistry"/>）を作り直し、実際の車両と合っているかを確かめる。
    /// 一覧は配置と同じく、管理用のルートの下に生成が管理するオブジェクトとして置く。
    /// </summary>
    public static class YakimaTankSceneRegistry
    {
        public const string RegistryName = "YakimaTankVehicleRegistry";

        /// <summary>シーンのすべての車両の同期の Udon。順番は階層の順（どのクライアントでも同じ番号になる）。</summary>
        public static List<YakimaTankVehicleSync> FindVehicles(Scene scene)
        {
            return Find<YakimaTankVehicleSync>(scene);
        }

        public static List<YakimaTankVehicleRegistry> FindRegistries(Scene scene)
        {
            return Find<YakimaTankVehicleRegistry>(scene);
        }

        /// <summary>全車両リセットの受付。開発ワールドのパネルに 1 個。製品の車両だけのシーンにはない。</summary>
        public static List<YakimaTankResetController> FindResetControllers(Scene scene)
        {
            return Find<YakimaTankResetController>(scene);
        }

        /// <summary>Bot のモードの設定の受付。開発ワールドのパネルに 1 個。Bot を入れていないシーンにはない。</summary>
        public static List<YakimaTankBotModeSettings> FindBotModeSettings(Scene scene)
        {
            return Find<YakimaTankBotModeSettings>(scene);
        }

        internal static List<YakimaTankBotPanelRow> FindBotRows(Scene scene)
        {
            return Find<YakimaTankBotPanelRow>(scene);
        }

        internal static List<YakimaTankBotModeButton> FindBotButtons(Scene scene)
        {
            return Find<YakimaTankBotModeButton>(scene);
        }

        internal static List<YakimaTankBotDriver> FindBotDrivers(Scene scene)
        {
            return Find<YakimaTankBotDriver>(scene);
        }

        private static List<T> Find<T>(Scene scene) where T : UdonSharpBehaviour
        {
            var found = new List<T>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (UdonBehaviour behaviour in root.GetComponentsInChildren<UdonBehaviour>(true))
                {
                    if (UdonSharpEditorUtility.GetUdonSharpBehaviourType(behaviour) == typeof(T))
                    {
                        found.Add((T)UdonSharpEditorUtility.GetProxyBehaviour(behaviour));
                    }
                }
            }

            return found;
        }

        /// <summary>
        /// 一覧と車両の開始姿勢と全車両リセットの受付が、実際の車両と合っていない所。空なら合っている。車両がなく一覧も受付もなければ空。
        /// 一覧が古いと、同じ人が持つ車両同士が当たる（すり抜けの組み合わせを一覧から作るため）。
        /// 開始姿勢がないと、途中参加した人が後でオーナーになったとき、その人が見た位置を開始姿勢にしてしまう（全車両リセット SPEC の 7 節）。
        /// 受付の参照が欠けると、ボタンを押しても全車を数えられず、完了の表示が出ない。
        /// Bot の構成は、なければ何も言わず、あれば欠け・重複・食い違いを確かめる。必ず要る開発ワールドでは <see cref="CheckBotField"/> も使う。
        /// </summary>
        public static List<string> Check(Scene scene)
        {
            var problems = new List<string>();
            List<YakimaTankVehicleSync> vehicles = FindVehicles(scene);
            List<YakimaTankVehicleRegistry> registries = FindRegistries(scene);
            if (registries.Count == 0)
            {
                if (vehicles.Count > 0)
                {
                    problems.Add("シーンの車両の一覧がありません。");
                }
            }
            else
            {
                CheckList(scene, registries, vehicles, problems);
            }

            CheckSpawnPoses(vehicles, problems);
            CheckSyncFormats(vehicles, problems);
            List<YakimaTankResetController> controllers = FindResetControllers(scene);
            CheckResetControllers(registries, vehicles, controllers, problems);
            problems.AddRange(YakimaTankBotPanelPlacement.StructureProblems(scene));
            YakimaTankBotPanelPlacement.CheckReferences(scene, registries, controllers, problems);
            return problems;
        }

        /// <summary>
        /// Bot の設定を操作できるフィールドの、最後の確かめ。<see cref="Check"/> が許す「Bot の構成がない」も、ここでは問題にする。
        /// 設定の受付とリセットの受付が 1 個ずつ、配置枠の数だけの行と Bot の部品、その 3 倍のボタンがあり、行ごとの車両・枠・チームが配置の対応情報と同じ。
        /// </summary>
        public static List<string> CheckBotField(Scene scene, IReadOnlyList<YakimaTankFieldVehicleInfo> vehicles)
        {
            var problems = new List<string>();
            List<YakimaTankBotModeSettings> settings = FindBotModeSettings(scene);
            int controllers = FindResetControllers(scene).Count;
            int rows = FindBotRows(scene).Count;
            int buttons = FindBotButtons(scene).Count;
            int expectedButtons = vehicles.Count * YakimaTankBotPanelPlacement.ButtonsPerRow;
            int drivers = FindBotDrivers(scene).Count;
            if (vehicles.Count == 0 || settings.Count != 1 || controllers != 1 || rows != vehicles.Count || buttons != expectedButtons || drivers != vehicles.Count)
            {
                problems.Add($"Bot の設定の受付 {settings.Count} 個・全車両リセットの受付 {controllers} 個・行 {rows} 行・ボタン {buttons} 個・Bot の部品 {drivers} 個です" +
                             $"（1 個・1 個・{vehicles.Count} 行・{expectedButtons} 個・{vehicles.Count} 個のはずです）。");
                return problems;
            }

            YakimaTankBotModeSettings receiver = settings[0];
            YakimaTankVehicleSync[] listed = receiver.registry == null ? null : receiver.registry.vehicles;
            if (listed == null || listed.Length != vehicles.Count || receiver.slotNames.Length != vehicles.Count || receiver.teamIds.Length != vehicles.Count ||
                receiver.displayNames.Length != vehicles.Count)
            {
                problems.Add("Bot の設定の受付の一覧か配置枠の情報の数が、配置枠の数と合いません。");
                return problems;
            }

            for (int index = 0; index < listed.Length; index++)
            {
                YakimaTankFieldVehicleInfo info = vehicles.FirstOrDefault(v => v.VehicleSync == listed[index]);
                if (info == null || receiver.slotNames[index] != info.SlotName || receiver.teamIds[index] != info.TeamId || receiver.displayNames[index] != info.DisplayName)
                {
                    problems.Add($"Bot の {index + 1} 行目の配置枠・チーム・車両の名前が、配置した車両と違います。");
                }

                YakimaTankBotDriver driver = YakimaTankBotPanelPlacement.DriverOf(receiver.rows[index]);
                if (info != null && (info.PatrolRoute.Length == 0 || driver == null || !YakimaTankBotPanelPlacement.SameRoute(driver, info.PatrolRoute, info.PatrolLoopStart)))
                {
                    problems.Add($"Bot の {index + 1} 行目の巡回の経路がないか、配置枠の経路と違います。");
                }
            }

            return problems;
        }

        /// <summary>
        /// 車両の生成 Prefab が同期形式3で生成された記録を持つか（#41 段階2）。
        /// 旧形式の生成物と形式3を同じワールドへ混ぜないため、記録のない車両は再生成を案内して止める。
        /// Prefab のインスタンスでない車両（unpack したもの等）は形式を確認できないので、同じく止める。
        /// </summary>
        private static void CheckSyncFormats(List<YakimaTankVehicleSync> vehicles, List<string> problems)
        {
            foreach (YakimaTankVehicleSync sync in vehicles)
            {
                string problem = SyncFormatProblem(sync.gameObject);
                if (problem != null)
                {
                    problems.Add(problem + ": " + PathOf(sync));
                }
            }
        }

        /// <summary>生成 Prefab（アセットか、そのインスタンス）の同期形式3の記録の問題。なければ null。</summary>
        internal static string SyncFormatProblem(GameObject root)
        {
            if (root == null)
            {
                return "車両がありません";
            }

            string path = AssetDatabase.GetAssetPath(root);
            if (string.IsNullOrEmpty(path))
            {
                path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
            }

            Object asset = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null)
            {
                return "車両の生成 Prefab を確認できません（unpack・ネスト・Variant を含む）。同期形式3で再生成した Prefab そのものを置き直してください";
            }

            if (!YakimaTankGenerationPlan.HasSyncFormat3Record(asset))
            {
                return $"車両の生成 Prefab（{path}）に同期形式3の記録がありません。旧形式の生成物とは混ぜられないので、同じ設定で再生成してから配置・ビルドしてください";
            }

            return EditorUtility.IsPersistent(root) ? null : InstanceValueProblem(root);
        }

        private const string SyncFormatConstName = "SyncFormat";
        private const string SyncFormatFieldName = "syncFormat";
        private const string ProgramSourcePath = "programSource";
        private const string SerializedProgramPath = "serializedProgramAsset";

        /// <summary>
        /// 配置インスタンスの実効値が、参照元の生成 Prefab と合わない所。なければ null。
        /// Prefab のラベルだけでは、シーンのインスタンスで Udon の値を上書きした配置が旧形式の値や古い参照のまま通る。
        /// 上書きの有無では見ない。U# が Play とビルドで C# 側を Udon 側へ写すと、値が同じでも上書きの記録ができるため。
        /// C# 側も見るのは、ビルドで C# 側が Udon 側へ写り、実効値になるため。
        /// Play 中は参照を比べない。実行時に一覧（registry）など車両の外の物が入るため（形式とプログラムは見る）。
        /// </summary>
        internal static string InstanceValueProblem(GameObject root)
        {
            GameObject instanceRoot = PrefabUtility.GetNearestPrefabInstanceRoot(root) ?? root;
            bool compareReferences = !EditorApplication.isPlaying;
            var problems = new List<string>();
            foreach (UdonBehaviour udon in instanceRoot.GetComponentsInChildren<UdonBehaviour>(true))
            {
                string where = PathOf(udon);
                var source = PrefabUtility.GetCorrespondingObjectFromSource(udon) as UdonBehaviour;
                if (source == null)
                {
                    problems.Add($"{where} の Udon が生成 Prefab にありません");
                    continue;
                }

                if (ProgramReference(udon, ProgramSourcePath) != ProgramReference(source, ProgramSourcePath) ||
                    ProgramReference(udon, SerializedProgramPath) != ProgramReference(source, SerializedProgramPath))
                {
                    problems.Add($"{where} の Udon のプログラムの参照が生成 Prefab と違います");
                    continue;
                }

                System.Type type = UdonSharpEditorUtility.GetUdonSharpBehaviourType(udon);
                FieldInfo formatConst = type?.GetField(SyncFormatConstName, BindingFlags.Public | BindingFlags.Static);
                byte? format = formatConst != null && formatConst.IsLiteral ? (byte?)(byte)formatConst.GetRawConstantValue() : null;

                foreach (string symbol in udon.publicVariables?.VariableSymbols.ToList() ?? new List<string>())
                {
                    udon.publicVariables.TryGetVariableValue(symbol, out object value);
                    object expected = source.publicVariables != null && source.publicVariables.TryGetVariableValue(symbol, out object sourceValue) ? sourceValue : null;
                    CompareValue($"{where} の Udon の {symbol}", symbol, value, expected, format, compareReferences, instanceRoot.transform, problems);
                }

                UdonSharpBehaviour proxy = type != null ? UdonSharpEditorUtility.GetProxyBehaviour(udon) : null;
                UdonSharpBehaviour sourceProxy = proxy != null ? UdonSharpEditorUtility.GetProxyBehaviour(source) : null;
                if (proxy == null || sourceProxy == null)
                {
                    continue;
                }

                foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    CompareValue($"{where} の {type.Name} の {field.Name}", field.Name, field.GetValue(proxy), field.GetValue(sourceProxy), format,
                        compareReferences, instanceRoot.transform, problems);
                }
            }

            return problems.Count == 0
                ? null
                : "配置した車両の値が生成 Prefab と合いません（旧い同期形式か古い参照）。インスタンスの上書きを元に戻すか、同期形式3で再生成した Prefab を置き直してください: " +
                  string.Join(" / ", problems);
        }

        private static void CompareValue(string label, string name, object value, object expected, byte? format, bool compareReferences,
            Transform root, List<string> problems)
        {
            if (name == SyncFormatFieldName && format.HasValue)
            {
                if (!(value is byte actual && actual == format.Value))
                {
                    problems.Add($"{label}（同期形式）が {value} です（今の形式は {format.Value}）");
                }
            }
            else if (compareReferences && !SameReference(value, expected, root))
            {
                problems.Add($"{label} が、生成 Prefab と違う物を指しています");
            }
        }

        private static Object ProgramReference(UdonBehaviour udon, string path)
        {
            return new SerializedObject(udon).FindProperty(path)?.objectReferenceValue;
        }

        /// <summary>
        /// オブジェクトの参照としての一致。オブジェクトでない値（調整値など）は比べない。利用者がインスタンスで変えてよい値まで止めないため。
        /// null の配列は空とみなす。Udon 側の表と C# 側で、空の配列の持ち方が違うことがあるため。
        /// </summary>
        private static bool SameReference(object actual, object expected, Transform root)
        {
            if (actual is System.Array || expected is System.Array)
            {
                if (!IsReferenceArray(actual) && !IsReferenceArray(expected))
                {
                    return true;
                }

                var actualItems = actual as System.Array;
                var expectedItems = expected as System.Array;
                int length = actualItems?.Length ?? 0;
                if (length != (expectedItems?.Length ?? 0))
                {
                    return false;
                }

                for (int i = 0; i < length; i++)
                {
                    if (!SameReference(actualItems.GetValue(i), expectedItems.GetValue(i), root))
                    {
                        return false;
                    }
                }

                return true;
            }

            var actualObject = actual as Object;
            var expectedObject = expected as Object;
            if (actualObject == null)
            {
                return expectedObject == null;
            }

            if (EditorUtility.IsPersistent(actualObject))
            {
                return actualObject == expectedObject;
            }

            GameObject owner = actualObject is Component component ? component.gameObject : actualObject as GameObject;
            return owner != null && owner.transform.IsChildOf(root) && PrefabUtility.GetCorrespondingObjectFromSource(actualObject) == expectedObject;
        }

        private static bool IsReferenceArray(object value)
        {
            return value is System.Array array && typeof(Object).IsAssignableFrom(array.GetType().GetElementType());
        }

        /// <summary>
        /// 受付は 1 個で、シーンの一覧を指し、一覧に車両があり、表示の文字とボタンの面があり、押す当たり判定がボタンの面と同じ GameObject にある。
        /// 受付のないシーン（製品の車両だけ）は確かめない。
        /// </summary>
        private static void CheckResetControllers(List<YakimaTankVehicleRegistry> registries, List<YakimaTankVehicleSync> vehicles,
            List<YakimaTankResetController> controllers, List<string> problems)
        {
            if (controllers.Count > 1)
            {
                problems.Add($"全車両リセットの受付が {controllers.Count} 個あります（1 つにしてください）。");
            }

            foreach (YakimaTankResetController controller in controllers)
            {
                if (!controller.gameObject.activeInHierarchy)
                {
                    problems.Add("全車両リセットの受付が非表示になっています: " + PathOf(controller));
                }

                if (controller.registry == null || registries.Count == 0 || controller.registry != registries[0])
                {
                    problems.Add("全車両リセットの受付が、シーンの車両の一覧を指していません: " + PathOf(controller));
                }

                if (vehicles.Count == 0)
                {
                    problems.Add("全車両リセットの受付があるのに、シーンに車両がありません（0 台では完了しません）: " + PathOf(controller));
                }

                if (controller.statusText == null || controller.readyFace == null || controller.busyFace == null)
                {
                    problems.Add("全車両リセットの受付の表示（状態の文字かボタンの面）が欠けています: " + PathOf(controller));
                }

                if (controller.GetComponent<Collider>() == null)
                {
                    problems.Add("全車両リセットのボタンに、押す当たり判定がありません: " + PathOf(controller));
                }
            }
        }

        private static void CheckList(Scene scene, List<YakimaTankVehicleRegistry> registries, List<YakimaTankVehicleSync> vehicles, List<string> problems)
        {
            if (registries.Count > 1)
            {
                problems.Add($"シーンの車両の一覧が {registries.Count} 個あります（1 つにしてください）。");
            }

            if (!registries[0].gameObject.activeInHierarchy)
            {
                problems.Add("シーンの車両の一覧が非表示になっています: " + PathOf(registries[0]));
            }

            YakimaTankVehicleSync[] listed = registries[0].vehicles ?? new YakimaTankVehicleSync[0];
            if (listed.Any(v => v == null))
            {
                problems.Add("一覧に、消えた車両（空の項目）があります。");
            }

            foreach (YakimaTankVehicleSync duplicate in listed.Where(v => v != null).GroupBy(v => v).Where(g => g.Count() > 1).Select(g => g.Key))
            {
                problems.Add("一覧に同じ車両が 2 回以上あります: " + PathOf(duplicate));
            }

            foreach (YakimaTankVehicleSync missing in vehicles.Where(v => !listed.Contains(v)))
            {
                problems.Add("一覧に入っていない車両があります: " + PathOf(missing));
            }

            foreach (YakimaTankVehicleSync stranger in listed.Where(v => v != null && v.gameObject.scene != scene))
            {
                problems.Add("一覧に、このシーンにない車両があります: " + PathOf(stranger));
            }

            foreach (NetworkIDPair stale in StaleNetworkIds(scene, vehicles).SelectMany(found => found.Value))
            {
                problems.Add($"車両の Network ID {stale.ID} の型が古いままです: {PathOf(stale.gameObject.transform)}");
            }
        }

        private static void CheckSpawnPoses(List<YakimaTankVehicleSync> vehicles, List<string> problems)
        {
            problems.AddRange(vehicles.Select(SpawnPoseOf).Where(status => status.Problem != null).Select(status => status.Problem));
        }

        /// <summary>シーンの車両ごとの開始姿勢の状態（一覧と同じ、階層の順）。ビルドの前の確かめと同じ判定を、画面が車両ごとに見せるために使う。</summary>
        internal static List<YakimaTankSpawnPoseStatus> SpawnPoses(Scene scene)
        {
            return FindVehicles(scene).Select(SpawnPoseOf).ToList();
        }

        /// <summary>
        /// 車両の同期から車体を引けるか、開始姿勢が記録されていて、今の車体の位置・向きと合うか。
        /// 実行中は位置・向きを比べない（車体が走っているので、今の値は開始姿勢ではない）。
        /// </summary>
        private static YakimaTankSpawnPoseStatus SpawnPoseOf(YakimaTankVehicleSync sync)
        {
            YakimaTankVehicle vehicle = sync.vehicle;
            var status = new YakimaTankSpawnPoseStatus { Sync = sync, Vehicle = vehicle, Path = PathOf(sync) };
            if (vehicle == null || vehicle.body == null || !vehicle.transform.IsChildOf(sync.transform))
            {
                status.State = YakimaTankSpawnPoseState.WrongBody;
                status.Problem = "車両の同期が、自分の車体（YakimaTankVehicle と Rigidbody）を指していません: " + status.Path;
                return status;
            }

            status.Position = vehicle.body.transform.position;
            status.Rotation = vehicle.body.transform.rotation;
            status.Recorded = (vehicle.hasSpawnPose, vehicle.spawnPosition, vehicle.spawnRotation);
            if (!vehicle.hasSpawnPose)
            {
                status.State = YakimaTankSpawnPoseState.Missing;
                status.Problem = "車両の開始姿勢が記録されていません: " + status.Path;
            }
            else if (!EditorApplication.isPlaying && !SpawnPoseMatches(vehicle))
            {
                status.State = YakimaTankSpawnPoseState.Moved;
                status.Problem = $"車両の開始姿勢 {vehicle.spawnPosition} が、今の位置 {status.Position} か向きと違います: {status.Path}";
            }

            return status;
        }

        private static bool SpawnPoseMatches(YakimaTankVehicle vehicle)
        {
            Transform body = vehicle.body.transform;
            return vehicle.hasSpawnPose
                   && Vector3.Distance(vehicle.spawnPosition, body.position) <= YakimaTankScenePlacement.PositionTolerance
                   && Quaternion.Angle(vehicle.spawnRotation, body.rotation) <= YakimaTankScenePlacement.AngleTolerance;
        }

        /// <summary>
        /// 各車両の開始姿勢を、編集中の車体の位置・向きにして車両のインスタンスへ記録し、記録した車両のパスを返す。合っていれば書かない。
        /// 開始姿勢は車体の位置から決まる値なので、手で動かした車両も、手で書き換えた開始姿勢も、今の位置で記録し直す。
        /// 書くのは U# の C# 側だけ。編集中に Udon 側へ写すと、車両の Udon の全部の値が Prefab の上書きとして固まり、再生成の値が入らなくなる。
        /// Udon 側へは、Play とビルドのときに U# がシーンの全部の U# の部品について写す。
        /// 実行中は記録しない（車体が走っているので、今の値は開始姿勢ではない）。
        /// </summary>
        public static List<string> RecordSpawnPoses(Scene scene)
        {
            var recorded = new List<string>();
            if (EditorApplication.isPlaying)
            {
                return recorded;
            }

            foreach (YakimaTankVehicleSync sync in FindVehicles(scene))
            {
                YakimaTankVehicle vehicle = sync.vehicle;
                if (vehicle == null || vehicle.body == null || !vehicle.transform.IsChildOf(sync.transform) || SpawnPoseMatches(vehicle))
                {
                    continue;
                }

                Transform body = vehicle.body.transform;
                var serialized = new SerializedObject(vehicle);
                serialized.FindProperty(nameof(YakimaTankVehicle.hasSpawnPose)).boolValue = true;
                serialized.FindProperty(nameof(YakimaTankVehicle.spawnPosition)).vector3Value = body.position;
                serialized.FindProperty(nameof(YakimaTankVehicle.spawnRotation)).quaternionValue = body.rotation;
                serialized.ApplyModifiedProperties();
                recorded.Add(PathOf(sync));
            }

            if (recorded.Count > 0)
            {
                EditorSceneManager.MarkSceneDirty(scene);
            }

            return recorded;
        }

        /// <summary>
        /// シーンの記述子ごとに、車両の中の GameObject を指し、記録した型が今の型と違う Network ID。
        /// 型が記録されていない ID は古いシーンのもので、SDK も合うとみなすので含めない。
        /// </summary>
        private static List<KeyValuePair<INetworkIDContainer, List<NetworkIDPair>>> StaleNetworkIds(Scene scene, List<YakimaTankVehicleSync> vehicles)
        {
            var found = new List<KeyValuePair<INetworkIDContainer, List<NetworkIDPair>>>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (INetworkIDContainer container in root.GetComponentsInChildren<INetworkIDContainer>(true))
                {
                    List<NetworkIDPair> stale = (container.NetworkIDCollection ?? new List<NetworkIDPair>())
                        .Where(pair => pair.gameObject != null
                                       && vehicles.Any(vehicle => pair.gameObject.transform.IsChildOf(vehicle.transform))
                                       && pair.SerializedTypeNames != null && pair.SerializedTypeNames.Count > 0
                                       && !pair.SerializedTypeNames.SequenceEqual(NetworkIDAssignment.GetSerializedTypes(pair.gameObject)))
                        .ToList();
                    if (stale.Count > 0)
                    {
                        found.Add(new KeyValuePair<INetworkIDContainer, List<NetworkIDPair>>(container, stale));
                    }
                }
            }

            return found;
        }

        /// <summary>
        /// 車両の中を指す、型の古い Network ID を記述子から外し、外した GameObject のパスを返す。外した分は、ビルドのときに SDK が新しい ID を付ける。
        /// 0.2.0 までにビルドしたシーンでは、車両のルートに同期の Udon を足す前の型が記録されていて、SDK のビルドの前処理が型の違いで止まるため。
        /// 車両の外の ID と、型の合う ID は変えない。
        /// </summary>
        public static List<string> RemoveStaleNetworkIds(Scene scene)
        {
            var removed = new List<string>();
            foreach (KeyValuePair<INetworkIDContainer, List<NetworkIDPair>> found in StaleNetworkIds(scene, FindVehicles(scene)))
            {
                var descriptor = (Component)found.Key;
                Undo.RecordObject(descriptor, "YakimaTank の Network ID");
                found.Key.NetworkIDCollection = found.Key.NetworkIDCollection.Where(pair => !found.Value.Contains(pair)).ToList();
                removed.AddRange(found.Value.Select(pair => $"{pair.ID} {PathOf(pair.gameObject.transform)}"));
                EditorUtility.SetDirty(descriptor);
                PrefabUtility.RecordPrefabInstancePropertyModifications(descriptor);
            }

            if (removed.Count > 0)
            {
                EditorSceneManager.MarkSceneDirty(scene);
            }

            return removed;
        }

        /// <summary>
        /// 一覧を作り直し、車両の開始姿勢を記録する（<see cref="RecordSpawnPoses"/>）。今と同じなら書かない（シーンを変えない）。
        /// 作ったか書き換えたら true。シーンの保存は呼び出し側が行う。
        /// </summary>
        public static bool Rebuild(Scene scene)
        {
            bool listed = RebuildList(scene);
            return RecordSpawnPoses(scene).Count > 0 || listed;
        }

        /// <summary>一覧を作り直す。管理用のルートの下になければ作る。中身が今と同じなら書かない。作ったか書き換えたら true。</summary>
        private static bool RebuildList(Scene scene)
        {
            YakimaTankVehicleSync[] vehicles = FindVehicles(scene).ToArray();
            List<YakimaTankVehicleRegistry> registries = FindRegistries(scene);
            YakimaTankVehicleRegistry registry = registries.FirstOrDefault();
            bool changed = false;
            if (registry == null)
            {
                GameObject managed = scene.GetRootGameObjects().FirstOrDefault(g => g.name == YakimaTankScenePlacement.RootName);
                if (managed == null)
                {
                    managed = YakimaTankSetupService.CreateInScene(scene, YakimaTankScenePlacement.RootName);
                    Undo.RegisterCreatedObjectUndo(managed, "YakimaTank の車両の一覧");
                }

                GameObject holder = YakimaTankSetupService.CreateInScene(scene, RegistryName);
                Undo.RegisterCreatedObjectUndo(holder, "YakimaTank の車両の一覧");
                holder.transform.SetParent(managed.transform, false);
                registry = UdonSharpUndo.AddComponent<YakimaTankVehicleRegistry>(holder);
                UdonSharpEditorUtility.GetBackingUdonBehaviour(registry).SyncMethod = VRC.SDKBase.Networking.SyncType.None;
                changed = true;
            }

            if (changed || !(registry.vehicles ?? new YakimaTankVehicleSync[0]).SequenceEqual(vehicles))
            {
                Undo.RecordObject(registry, "YakimaTank の車両の一覧");
                YakimaTankVehicleSync[] before = registry.vehicles ?? new YakimaTankVehicleSync[0];
                registry.vehicles = vehicles;
                UdonSharpEditorUtility.CopyProxyToUdon(registry);
                EditorUtility.SetDirty(registry);
                EditorUtility.SetDirty(UdonSharpEditorUtility.GetBackingUdonBehaviour(registry));
                YakimaTankBotPanelPlacement.FollowRegistry(scene, registry, before);
                changed = true;
            }

            if (changed)
            {
                EditorSceneManager.MarkSceneDirty(scene);
            }

            return changed;
        }

        /// <summary>
        /// 配置とウィンドウの更新から呼ぶ。一覧を作り直し、車両の開始姿勢を記録し、車両の型の古い Network ID を外す。変えた所を返す（なければ空）。
        /// 開始姿勢のない既存のシーンも、車両を置き直さずにここで記録できる。
        /// </summary>
        public static List<string> Update(Scene scene)
        {
            var changes = new List<string>();
            if (RebuildList(scene))
            {
                changes.Add($"シーンの車両の一覧を作り直した: {YakimaTankScenePlacement.RootName}/{RegistryName}");
            }

            List<string> recorded = RecordSpawnPoses(scene);
            if (recorded.Count > 0)
            {
                changes.Add("車両の開始姿勢を、今の位置と向きで記録した: " + string.Join(", ", recorded));
            }

            List<string> removed = RemoveStaleNetworkIds(scene);
            if (removed.Count > 0)
            {
                changes.Add("型の古い車両の Network ID を外した（ビルドで新しく付く）: " + string.Join(", ", removed));
            }

            return changes;
        }

        private static string PathOf(Component component)
        {
            var names = new List<string>();
            for (Transform node = component.transform; node != null; node = node.parent)
            {
                names.Insert(0, node.name);
            }

            return string.Join("/", names);
        }
    }

    /// <summary>
    /// VRChat SDK のビルドの前に、一覧と車両の開始姿勢と全車両リセットの受付が実際の車両と合っているかを確かめ、合わなければビルドを止める。
    /// ダイアログは出さない（自動のビルドが止まったまま待つため）。理由と直し方はログに出す。
    /// </summary>
    public sealed class YakimaTankRegistryBuildCheck : IVRCSDKBuildRequestedCallback
    {
        public int callbackOrder => 0;

        public bool OnBuildRequested(VRCSDKRequestedBuildType requestedBuildType)
        {
            return requestedBuildType != VRCSDKRequestedBuildType.Scene || Allows(SceneManager.GetActiveScene());
        }

        public static bool Allows(Scene scene)
        {
            // 型の古い Network ID は、ここで外せば SDK の前処理が新しい ID を付けるので、止めずに直す。
            List<string> removed = YakimaTankSceneRegistry.RemoveStaleNetworkIds(scene);
            if (removed.Count > 0)
            {
                Debug.LogWarning("[YakimaTank] 型の古い車両の Network ID を外しました。ビルドで新しい ID が付きます。シーンを保存してください: " + string.Join(", ", removed));
            }

            List<string> problems = YakimaTankSceneRegistry.Check(scene);
            if (problems.Count == 0)
            {
                return true;
            }

            Debug.LogError("[YakimaTank] シーンの車両の一覧か車両の開始姿勢か同期形式か全車両リセットの受付か Bot の設定の行が実際の車両と合わないので、ビルドを止めました。" +
                           "セットアップウィンドウの「シーンの車両一覧を更新」を押してから（同期形式の記録がない車両は再生成、受付と行は参照と部品を直してから）、もう一度ビルドしてください。\n" +
                           string.Join("\n", problems));
            return false;
        }
    }
}
