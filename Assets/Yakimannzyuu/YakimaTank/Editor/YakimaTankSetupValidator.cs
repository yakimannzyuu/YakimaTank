using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    public enum SetupSeverity
    {
        Error,
        Warning
    }

    /// <summary>
    /// 診断の理由の分類。画面に出さない項目（車両構成）の診断を、ふつうの入力の誤りと分けて、修正先へ結び付けるのに使う。
    /// </summary>
    public enum SetupDiagnosticReason
    {
        /// <summary>入力の誤り・不足。</summary>
        Input,

        /// <summary>設定には入るが、今の版では生成できない値（プロトタイプ以降）。</summary>
        AfterPrototype,

        /// <summary>値は保持して生成できるが、今の版では使わない。</summary>
        NotUsedYet,

        /// <summary>元のモデルを替えた後などに残った、今のモデルにない部位への参照。</summary>
        OldReference
    }

    public sealed class SetupDiagnostic
    {
        public SetupSeverity Severity;

        /// <summary>設定アセットのフィールド名（どの項目か）。配列の要素の中は「turrets[0].barrel」の形。全体に関わるものは空。</summary>
        public string Field;

        public string Message;

        public SetupDiagnosticReason Reason;

        /// <summary>
        /// 直す欄（左右の重複なら両方）。最初の 1 つが、この診断を数える手順を決める。空なら <see cref="Field"/> の欄だけ。
        /// Field を要素の識別子に変えないのは、連携と一括反映が項目名のまま比べているため。
        /// </summary>
        internal IReadOnlyList<YakimaTankDiagnosticPlace> Places = new YakimaTankDiagnosticPlace[0];

        public override string ToString()
        {
            return $"{Severity} {Field}: {Message}";
        }
    }

    /// <summary>生成の前の検証。Error が 1 つでもあれば生成しない。未実装の機能は Warning にして、合格と区別する。</summary>
    public static class YakimaTankSetupValidator
    {
        /// <summary>戦車とプレイヤーの当たりを外すのに使う、VRChat の標準のレイヤー。</summary>
        public const string WalkthroughLayer = "Walkthrough";

        /// <summary>診断を 1 つ足す。places は直す欄（<see cref="SetupDiagnostic.Places"/>）。</summary>
        private delegate void Report(string field, string message, params YakimaTankDiagnosticPlace[] places);

        /// <summary>テストで、レイヤーがないプロジェクトを再現するための口。</summary>
        internal static Func<string, int> LayerLookupForTests;

        public static int FindLayer(string name)
        {
            return LayerLookupForTests != null ? LayerLookupForTests(name) : LayerMask.NameToLayer(name);
        }

        /// <summary>元のモデルの中で、トリガーでないコライダー。生成 Prefab の中で無効にする。</summary>
        public static IEnumerable<Collider> SolidModelColliders(GameObject model)
        {
            return model == null
                ? Enumerable.Empty<Collider>()
                : model.GetComponentsInChildren<Collider>(true).Where(c => !c.isTrigger);
        }

        /// <summary>配列の要素の中の項目名（例：turrets[0].barrel）。</summary>
        public static string ElementField(string array, int index, string member)
        {
            return $"{array}[{index}].{member}";
        }

        /// <summary>0.7.0 の生成が使う砲塔（要素 0）の砲塔・砲身の項目名。</summary>
        public static readonly string TurretField = ElementField(nameof(YakimaTankSetupSettingsV0_8.turrets), 0, nameof(YakimaTankTurretEntry.turret));

        public static readonly string BarrelField = ElementField(nameof(YakimaTankSetupSettingsV0_8.turrets), 0, nameof(YakimaTankTurretEntry.barrel));

        /// <summary>要素 0 の明示砲口（任意）の項目名。</summary>
        public static readonly string MuzzleField = ElementField(nameof(YakimaTankSetupSettingsV0_8.turrets), 0, nameof(YakimaTankTurretEntry.muzzle));

        /// <summary>
        /// この版で変更してよい設定かの共通判定（型と設定版、RF-01）。変更できなければ理由を返す。
        /// 設定の保存・生成・配置・Play 保存・履帯クリップの適用は、ほかの判定や書き込みより先にこれを呼び、
        /// 旧設定（<see cref="YakimaTankSetupSettings"/>）と版8以外の設定には何も書かない。
        /// </summary>
        internal static string UnsupportedSettingsProblem(UnityEngine.Object settings)
        {
            // 破棄済み・未割り当ての Unity 参照も「ない」として扱う。
            if (settings == null)
            {
                return "設定アセットがありません。";
            }

            if (settings is YakimaTankSetupSettings legacy)
            {
                return $"旧設定（設定版 {legacy.schemaVersion}）は、この版の YakimaTank（設定版 {YakimaTankSetupSettingsV0_8.CurrentSchemaVersion}）では変更できません。自動変換は行いません。新しい設定を作り直してください。";
            }

            if (!(settings is YakimaTankSetupSettingsV0_8 current))
            {
                return $"YakimaTank の設定アセットではありません（{settings.GetType().Name}）。";
            }

            return current.schemaVersion == YakimaTankSetupSettingsV0_8.CurrentSchemaVersion
                ? null
                : $"設定の版 {current.schemaVersion} は、この版の YakimaTank（設定版 {YakimaTankSetupSettingsV0_8.CurrentSchemaVersion}）では読めません。自動変換は行いません。新しい設定を作り直してください。";
        }

        public static List<SetupDiagnostic> Validate(YakimaTankSetupSettingsV0_8 settings)
        {
            var diagnostics = new List<SetupDiagnostic>();
            void Error(string field, string message, params YakimaTankDiagnosticPlace[] places) =>
                diagnostics.Add(new SetupDiagnostic { Severity = SetupSeverity.Error, Field = field, Message = message, Places = places });
            void Warning(string field, string message, params YakimaTankDiagnosticPlace[] places) =>
                diagnostics.Add(new SetupDiagnostic { Severity = SetupSeverity.Warning, Field = field, Message = message, Places = places });
            void Add(SetupSeverity severity, SetupDiagnosticReason reason, string field, string message) =>
                diagnostics.Add(new SetupDiagnostic { Severity = severity, Reason = reason, Field = field, Message = message });

            if (settings == null)
            {
                Error(string.Empty, "設定アセットがありません。");
                return diagnostics;
            }

            string unsupported = UnsupportedSettingsProblem(settings);
            if (unsupported != null)
            {
                Error(nameof(settings.schemaVersion), unsupported);
                return diagnostics;
            }

            if (FindLayer(WalkthroughLayer) < 0)
            {
                Error(string.Empty, $"レイヤー {WalkthroughLayer} がありません。VRChat のレイヤーの設定（VRChat SDK の Control Panel の Builder にある Setup Layers）をしてください。戦車とプレイヤーの当たりを外すのに使います。");
            }

            ValidateStructure(settings, Add);
            ValidateModel(settings, Error, Warning);
            diagnostics.AddRange(OldReferences(settings));
            ValidateValues(settings, Error);
            ValidateOutput(settings, Error);
            return diagnostics;
        }

        /// <summary>
        /// 車両構成（駆動方式・砲塔の数・座席のロール・装甲）。設定には入るが、今の版で生成できるのは既定の形だけ（FX-STR-01）。
        /// 0.7.0 の画面に出さない項目なので、理由を分けて、修正先へ結び付けられるようにする。
        /// </summary>
        private static void ValidateStructure(YakimaTankSetupSettingsV0_8 settings, Action<SetupSeverity, SetupDiagnosticReason, string, string> add)
        {
            if (settings.driveType != YakimaTankDriveType.WheelCollider)
            {
                add(SetupSeverity.Error, SetupDiagnosticReason.AfterPrototype, nameof(settings.driveType),
                    $"駆動方式 {settings.driveType} はプロトタイプ以降です。今の版で生成できるのは {YakimaTankDriveType.WheelCollider} だけです。");
            }

            int turretCount = settings.turrets?.Length ?? 0;
            if (turretCount == 0)
            {
                add(SetupSeverity.Error, SetupDiagnosticReason.AfterPrototype, nameof(settings.turrets),
                    "砲塔がありません。今の版で生成できるのは、砲塔が 1 つの車両だけです（砲塔のない車両はプロトタイプ以降）。砲塔と砲身を選んでください。");
            }
            else if (turretCount > 1)
            {
                add(SetupSeverity.Error, SetupDiagnosticReason.AfterPrototype, nameof(settings.turrets),
                    $"砲塔が {turretCount} 組あります。今の版で生成できるのは 1 組だけです（複数の砲塔はプロトタイプ以降）。残す組を決めて、ほかの組を消してください（自動では消しません）。");
            }

            YakimaTankCrewOperations missing = YakimaTankCrewOperations.All & ~YakimaTankCrewRoleDefinition.Operations(settings.seatRoles);
            if (missing != YakimaTankCrewOperations.None)
            {
                var roles = new List<string>();
                if ((missing & YakimaTankCrewOperations.Drive) != 0)
                {
                    roles.Add("操縦（走行）");
                }

                if ((missing & (YakimaTankCrewOperations.Aim | YakimaTankCrewOperations.Fire)) != 0)
                {
                    roles.Add("砲手（照準と発射）");
                }

                add(SetupSeverity.Error, SetupDiagnosticReason.AfterPrototype, nameof(settings.seatRoles),
                    $"座席のロールに {string.Join("・", roles)} がありません。座席が 1 つなので、操縦と砲手の両方を持たせてください（座席ごとにロールを分けるのはプロトタイプ以降）。");
            }

            int armorCount = settings.armorZones?.Length ?? 0;
            if (armorCount > 0)
            {
                add(SetupSeverity.Warning, SetupDiagnosticReason.NotUsedYet, nameof(settings.armorZones),
                    $"装甲の要素が {armorCount} 個あります。値は保持して生成しますが、今の版ではダメージに使いません（ダメージは一律）。");
            }
        }

        public static bool HasErrors(IEnumerable<SetupDiagnostic> diagnostics)
        {
            return diagnostics.Any(d => d.Severity == SetupSeverity.Error);
        }

        /// <summary>
        /// 今のモデルにない部位を指す参照。任意の欄（回すだけの輪・履帯の対象）と、画面に出さない装甲・2 組目以降の砲塔も止める。
        /// 必須の欄と砲口は <see cref="ValidateModel"/> が理由を分けて Error にするので、二重に出さない。
        /// </summary>
        private static IEnumerable<SetupDiagnostic> OldReferences(YakimaTankSetupSettingsV0_8 settings)
        {
            return YakimaTankModelRebind.OldFields(settings)
                .Where(field => field != nameof(settings.body) &&
                                !field.StartsWith(nameof(settings.leftWheels) + "[") && !field.StartsWith(nameof(settings.rightWheels) + "[") &&
                                !field.StartsWith(nameof(settings.turrets) + "[0]."))
                .Select(field => new SetupDiagnostic
                {
                    Severity = SetupSeverity.Error,
                    Reason = SetupDiagnosticReason.OldReference,
                    Field = field,
                    Message = "今のモデルにない部位を指しています。手順 1 の「差し替えで確認する項目」で結び直すか、外してください。" +
                              "そこで外せない欄（装甲や 2 組目以降の砲塔）が要らないときは、設定アセットの Inspector で消してください。",
                    Places = new[] { YakimaTankDiagnosticPlace.At(settings, field) }
                });
        }

        private static void ValidateModel(YakimaTankSetupSettingsV0_8 settings, Report error, Report warning)
        {
            GameObject model = settings.modelPrefab;
            if (model == null)
            {
                error(nameof(settings.modelPrefab), "元のモデルがありません。");
                return;
            }

            string modelPath = AssetDatabase.GetAssetPath(model);
            if (string.IsNullOrEmpty(modelPath) || PrefabUtility.GetPrefabAssetType(model) == PrefabAssetType.NotAPrefab)
            {
                error(nameof(settings.modelPrefab), "元のモデルは、モデル（FBX など）か Prefab のアセットにしてください。シーンのオブジェクトは使えません。");
                return;
            }

            if (model.transform.parent != null)
            {
                error(nameof(settings.modelPrefab), "元のモデルは、アセットのいちばん上の GameObject にしてください。");
                return;
            }

            // 砲塔の数の誤りは車両構成の検証で出す。ここでは要素 0 だけを見る（2 組以上でも、要素 0 の誤りは分かるように出す）。
            YakimaTankTurretEntry first = settings.FirstTurret;
            Transform turret = first?.turret;
            Transform barrel = first?.barrel;

            if (settings.body == null)
            {
                error(nameof(settings.body), "車体がありません。");
            }
            else if (!BelongsTo(settings.body, model, modelPath))
            {
                error(nameof(settings.body), "車体が、元のモデルの中を指していません。");
            }
            else if (!YakimaTankBounds.TryGetOwnBounds(settings.body, settings.body, out _, turret, barrel))
            {
                error(nameof(settings.body), "車体の範囲を求められません。砲塔と砲身を除くと、車体の下にメッシュがありません。車体には、車体のメッシュがある階層を選んでください。");
            }

            YakimaTankDiagnosticPlace At(string list, int index) => YakimaTankDiagnosticPlace.At(settings, $"{list}[{index}]");

            ValidateWheels(settings.leftWheels, nameof(settings.leftWheels), model, modelPath, error, At);
            ValidateWheels(settings.rightWheels, nameof(settings.rightWheels), model, modelPath, error, At);

            foreach ((string field, Transform[] wheels) in new[]
                     {
                         (nameof(settings.leftWheels), settings.leftWheels),
                         (nameof(settings.rightWheels), settings.rightWheels),
                         (nameof(settings.leftExtraWheels), settings.leftExtraWheels),
                         (nameof(settings.rightExtraWheels), settings.rightExtraWheels)
                     })
            {
                ValidateWheelHierarchy(wheels, field, model, settings.body, turret, barrel, error, At);
            }

            Transform[] left = settings.leftWheels ?? new Transform[0];
            Transform[] right = settings.rightWheels ?? new Transform[0];
            foreach (Transform shared in left.Where(t => t != null).Intersect(right.Where(t => t != null)))
            {
                error(nameof(settings.rightWheels), $"同じ転輪が左右の両方にあります: {YakimaTankModelPaths.GetPath(shared, model.transform)}",
                    At(nameof(settings.leftWheels), Array.IndexOf(left, shared)), At(nameof(settings.rightWheels), Array.IndexOf(right, shared)));
            }

            ValidateNestedWheels(left, right, model, modelPath, error, At);

            int leftCount = settings.leftWheels?.Length ?? 0;
            int rightCount = settings.rightWheels?.Length ?? 0;
            if (leftCount > 0 && rightCount > 0 && leftCount != rightCount)
            {
                warning(nameof(settings.rightWheels), $"左右の転輪の数が違います（左 {leftCount}・右 {rightCount}）。まっすぐ進まないことがあります。",
                    YakimaTankDiagnosticPlace.Of(nameof(settings.leftWheels)), YakimaTankDiagnosticPlace.Of(nameof(settings.rightWheels)));
            }

            if (settings.wheelRadius <= 0f)
            {
                ValidateMeshlessWheels(left, right, model, modelPath, error, At);
            }

            if (first != null && turret == null)
            {
                error(TurretField, "砲塔がありません。砲塔を左右に回し、座席をその上に付いて行かせます。");
            }
            else if (turret != null && !BelongsTo(turret, model, modelPath))
            {
                error(TurretField, "砲塔が、元のモデルの中を指していません。");
            }

            List<string> solid = SolidModelColliders(model).Select(c => YakimaTankModelPaths.GetPath(c.transform, model.transform) + " の " + c.GetType().Name).ToList();
            if (solid.Count > 0)
            {
                warning(nameof(settings.modelPrefab),
                    "元のモデルにトリガーでないコライダーがあります。プレイヤーと当たり、車体の物理にも入るので、生成 Prefab の中で無効にします（元のアセットは変えません）: " +
                    string.Join(", ", solid));
            }

            if (first == null)
            {
                return;
            }

            string muzzleProblem = YakimaTankMuzzle.Problem(settings);
            if (barrel == null)
            {
                error(BarrelField, "砲身がありません。砲身を上下に回し、前の端から撃ちます。");
            }
            else if (!BelongsTo(barrel, model, modelPath))
            {
                error(BarrelField, "砲身が、元のモデルの中を指していません。");
            }
            else if (turret != null && (barrel == turret || !barrel.IsChildOf(turret)))
            {
                error(BarrelField, "砲身が、砲塔の下（子孫）にありません。砲身は砲塔と一緒に左右に回します。");
            }
            else if (first.muzzle == null && muzzleProblem == null &&
                     !YakimaTankMuzzle.TryLocate(barrel, null, Matrix4x4.identity, out _, out _))
            {
                error(BarrelField,
                    $"砲身の下に、メッシュも砲口の印もありません。ボーンで砲身を回すモデルは、砲口を選ぶか、砲身の下の砲口の位置に、名前に「{YakimaTankSetupService.MuzzleMarker}」を含む GameObject を置いてください。");
            }

            if (muzzleProblem != null)
            {
                error(MuzzleField, muzzleProblem);
            }
        }

        private static void ValidateWheels(Transform[] wheels, string field, GameObject model, string modelPath, Report error,
            Func<string, int, YakimaTankDiagnosticPlace> at)
        {
            if (wheels == null || wheels.Length == 0)
            {
                error(field, "転輪がありません。");
                return;
            }

            for (int index = 0; index < wheels.Length; index++)
            {
                Transform wheel = wheels[index];
                int first = Array.IndexOf(wheels, wheel);
                if (wheel == null)
                {
                    error(field, $"{index} 番目の転輪が空です。", at(field, index));
                }
                else if (!BelongsTo(wheel, model, modelPath))
                {
                    error(field, $"{index} 番目の転輪が、元のモデルの中を指していません。", at(field, index));
                }
                else if (first < index)
                {
                    error(field, $"同じ転輪が 2 回あります: {YakimaTankModelPaths.GetPath(wheel, model.transform)}", at(field, first), at(field, index));
                }
            }
        }

        /// <summary>
        /// 転輪の中に別の転輪があれば止める。輪をまとめる親と中の輪を両方入れると、同じ輪が 2 つの転輪になるため。
        /// 回すだけの輪は見ない。物理の輪が増えず、今までの設定が生成できなくなるため（候補からは外す）。
        /// </summary>
        private static void ValidateNestedWheels(Transform[] left, Transform[] right, GameObject model, string modelPath, Report error,
            Func<string, int, YakimaTankDiagnosticPlace> at)
        {
            var wheels = left.Select((wheel, index) => (Wheel: wheel, Field: nameof(YakimaTankSetupSettingsV0_8.leftWheels), Index: index))
                .Concat(right.Select((wheel, index) => (Wheel: wheel, Field: nameof(YakimaTankSetupSettingsV0_8.rightWheels), Index: index)))
                .Where(item => BelongsTo(item.Wheel, model, modelPath))
                .GroupBy(item => item.Wheel).Select(same => same.First()).ToArray();
            string PathOf(Transform wheel) => wheel == model.transform ? model.name : YakimaTankModelPaths.GetPath(wheel, model.transform);

            foreach (var parent in wheels)
            {
                var inner = wheels.Where(item => item.Wheel != parent.Wheel && item.Wheel.IsChildOf(parent.Wheel)).ToArray();
                if (inner.Length > 0)
                {
                    error(parent.Field, $"転輪が親子で重なっています: 「{PathOf(parent.Wheel)}」の中に、別の転輪（{string.Join("、", inner.Select(item => PathOf(item.Wheel)))}）があります。" +
                                        "親か、中の輪のどちらかを外してください。",
                        new[] { parent }.Concat(inner).Select(item => at(item.Field, item.Index)).ToArray());
                }
            }
        }

        /// <summary>
        /// 半径を求められない転輪。半径は全部の転輪で 1 つの値なので、輪の数だけ並べず 1 件にまとめる。
        /// 輪の行は、その側に 1 個だけならその要素、2 個以上なら列の見出しを指す。同じ文を輪の数だけ並べないため。
        /// </summary>
        private static void ValidateMeshlessWheels(Transform[] left, Transform[] right, GameObject model, string modelPath, Report error,
            Func<string, int, YakimaTankDiagnosticPlace> at)
        {
            var places = new List<YakimaTankDiagnosticPlace> { YakimaTankDiagnosticPlace.Of(nameof(YakimaTankSetupSettingsV0_8.wheelRadius)) };
            var sides = new List<string>();
            int count = 0;
            foreach ((string field, string side, Transform[] wheels) in new[]
                     {
                         (nameof(YakimaTankSetupSettingsV0_8.leftWheels), "左", left),
                         (nameof(YakimaTankSetupSettingsV0_8.rightWheels), "右", right)
                     })
            {
                int[] meshless = Enumerable.Range(0, wheels.Length)
                    .Where(index => BelongsTo(wheels[index], model, modelPath) && !YakimaTankBounds.HasMesh(wheels[index])).ToArray();
                if (meshless.Length == 0)
                {
                    continue;
                }

                count += meshless.Length;
                sides.Add($"{side} {meshless.Length} 個（{string.Join("、", meshless.Select(index => YakimaTankModelPaths.GetPath(wheels[index], model.transform)))}）");
                places.Add(meshless.Length == 1 ? at(field, meshless[0]) : YakimaTankDiagnosticPlace.Of(field));
            }

            if (count > 0)
            {
                error(nameof(YakimaTankSetupSettingsV0_8.wheelRadius),
                    $"転輪 {count} 個にメッシュがないので、半径を求められません。「転輪の半径」を入れてください（1 つの値を、左右のすべての転輪に使います）。\n対象：{string.Join("、", sides)}",
                    places.ToArray());
            }
        }

        /// <summary>
        /// 輪が、車体・砲塔・砲身そのものか、それらを子孫に持つ階層なら止める。表示のために回すと、照準・砲口・座席・命中の判定まで動くため。
        /// 砲塔や砲身の子孫は止めない。輪だけを動かしても、親のゲーム用の階層は動かないため。
        /// </summary>
        private static void ValidateWheelHierarchy(Transform[] wheels, string field, GameObject model, Transform body, Transform turret, Transform barrel,
            Report error, Func<string, int, YakimaTankDiagnosticPlace> at)
        {
            for (int index = 0; index < (wheels?.Length ?? 0); index++)
            {
                Transform wheel = wheels[index];
                if (wheel == null)
                {
                    continue;
                }

                foreach ((string name, Transform part) in new[] { ("車体", body), ("砲塔", turret), ("砲身", barrel) })
                {
                    if (part != null && part.IsChildOf(wheel))
                    {
                        // モデルのルートのパスは空になるので、名前を出す。
                        string path = wheel == model.transform ? model.name : YakimaTankModelPaths.GetPath(wheel, model.transform);
                        error(field, $"輪に、{name}か、{name}を含む階層が指定されています: {path}。輪を回すと{name}も動くので、輪だけの階層を選んでください。", at(field, index));
                        break;
                    }
                }
            }
        }

        public static bool BelongsTo(Transform transform, GameObject model, string modelPath)
        {
            return transform != null && AssetDatabase.GetAssetPath(transform) == modelPath && transform.root == model.transform;
        }

        private static void ValidateValues(YakimaTankSetupSettingsV0_8 settings, Report error)
        {
            void Positive(string field, float value)
            {
                if (!IsFinite(value) || value <= 0f)
                {
                    error(field, $"0 より大きい値にしてください（今は {value}）。");
                }
            }

            void NotNegative(string field, float value)
            {
                if (!IsFinite(value) || value < 0f)
                {
                    error(field, $"0 以上の値にしてください（今は {value}）。");
                }
            }

            Positive(nameof(settings.mass), settings.mass);
            Positive(nameof(settings.driveTorque), settings.driveTorque);
            NotNegative(nameof(settings.brakeTorque), settings.brakeTorque);
            NotNegative(nameof(settings.idleBrakeTorque), settings.idleBrakeTorque);
            Positive(nameof(settings.maxForwardSpeed), settings.maxForwardSpeed);
            NotNegative(nameof(settings.maxReverseSpeed), settings.maxReverseSpeed);
            NotNegative(nameof(settings.maxTurnRate), settings.maxTurnRate);
            Positive(nameof(settings.turnAcceleration), settings.turnAcceleration);
            NotNegative(nameof(settings.wheelRadius), settings.wheelRadius);
            Positive(nameof(settings.wheelMass), settings.wheelMass);
            Positive(nameof(settings.suspensionDistance), settings.suspensionDistance);
            NotNegative(nameof(settings.suspensionSpring), settings.suspensionSpring);
            NotNegative(nameof(settings.suspensionDamper), settings.suspensionDamper);
            Positive(nameof(settings.forwardFrictionStiffness), settings.forwardFrictionStiffness);
            Positive(nameof(settings.sidewaysFrictionStiffness), settings.sidewaysFrictionStiffness);
            void Finite(string field, Vector3 value)
            {
                if (!IsFinite(value.x) || !IsFinite(value.y) || !IsFinite(value.z))
                {
                    error(field, "数にしてください。");
                }
            }

            void Range(string field, float value, float min, float max, bool includeMin, bool includeMax)
            {
                bool aboveMin = includeMin ? value >= min : value > min;
                bool belowMax = includeMax ? value <= max : value < max;
                if (!IsFinite(value) || !aboveMin || !belowMax)
                {
                    error(field, $"{(includeMin ? "[" : "(")}{min}, {max}{(includeMax ? "]" : ")")} の範囲にしてください（今は {value}）。");
                }
            }

            Finite(nameof(settings.centerOfMassOffset), settings.centerOfMassOffset);
            Finite(nameof(settings.seatOffset), settings.seatOffset);
            Range(nameof(settings.gripThreshold), settings.gripThreshold, 0f, 1f, false, true);
            Range(nameof(settings.maxTwistAngle), settings.maxTwistAngle, 0f, 180f, false, true);
            Positive(nameof(settings.maxPushDistance), settings.maxPushDistance);
            Range(nameof(settings.reverseThreshold), settings.reverseThreshold, 0f, 1f, true, false);
            Range(nameof(settings.deadzone), settings.deadzone, 0f, 1f, true, false);
            Range(nameof(settings.sendInterval), settings.sendInterval, 0.05f, 1f, true, true);
            Range(nameof(settings.maxExtrapolation), settings.maxExtrapolation, 0f, 1f, true, true);
            NotNegative(nameof(settings.contactStopRate), settings.contactStopRate);
            NotNegative(nameof(settings.contactPushStrength), settings.contactPushStrength);
            NotNegative(nameof(settings.contactMaxPushAcceleration), settings.contactMaxPushAcceleration);
            Positive(nameof(settings.turretTurnRate), settings.turretTurnRate);
            Positive(nameof(settings.gunTurnRate), settings.gunTurnRate);
            Range(nameof(settings.gunPitchMin), settings.gunPitchMin, -90f, 0f, true, true);
            Range(nameof(settings.gunPitchMax), settings.gunPitchMax, 0f, 90f, true, true);
            Positive(nameof(settings.shellSpeed), settings.shellSpeed);
            NotNegative(nameof(settings.shellGravity), settings.shellGravity);
            Positive(nameof(settings.shellLifetime), settings.shellLifetime);
            if (!IsFinite(settings.reloadTime) || settings.reloadTime <= settings.sendInterval)
            {
                // 装填の時間が送る間隔以下だと、送る前に次を撃ち、ほかの人の画面で発射の表示がいつも欠ける（仕様書 0.5.0 の 1.4）。
                error(nameof(settings.reloadTime), $"同期の送る間隔（{settings.sendInterval}）より長くしてください（今は {settings.reloadTime}）。");
            }

            if (!IsFinite(settings.maxHealth) || settings.maxHealth < 1f)
            {
                error(nameof(settings.maxHealth), $"1 以上にしてください（今は {settings.maxHealth}）。");
            }

            NotNegative(nameof(settings.damage), settings.damage);
            NotNegative(nameof(settings.respawnDelay), settings.respawnDelay);
        }

        internal static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static void ValidateOutput(YakimaTankSetupSettingsV0_8 settings, Report error)
        {
            string path = settings.outputPrefabPath ?? string.Empty;
            if (!path.StartsWith("Assets/") || !path.EndsWith(".prefab") || path.Length <= "Assets/.prefab".Length)
            {
                error(nameof(settings.outputPrefabPath), "出力先は、Assets/ の下の .prefab にしてください（パッケージの中には書けません）。");
                return;
            }

            if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.Contains("/../") || path.Contains("\\"))
            {
                error(nameof(settings.outputPrefabPath), "出力先のパスに使えない文字があります。");
                return;
            }

            if (settings.modelPrefab != null && AssetDatabase.GetAssetPath(settings.modelPrefab) == path)
            {
                error(nameof(settings.outputPrefabPath), "出力先が元のモデルと同じです。元のモデルは変えません。");
                return;
            }

            // 生成は出力先を読み直して組み立て直すので、このツールで作っていない Prefab を指すと中身を壊してしまう。
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (existing != null && existing.GetComponent<YakimaTankVehicle>() == null)
            {
                error(nameof(settings.outputPrefabPath), "出力先に、このツールで作っていない Prefab があります。上書きしないので、別の出力先にしてください。");
                return;
            }

            // 履帯の表示用の Controller は、出力 Prefab ごとに生成が持つ。ほかのアセットや元のモデルの Controller を上書きしない。
            string claim = YakimaTankTrackDisplay.ClaimProblem(YakimaTankTrackDisplay.ControllerPath(path), existing, settings.modelPrefab);
            if (claim != null)
            {
                error(nameof(settings.outputPrefabPath), claim);
            }
        }
    }
}
