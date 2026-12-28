using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UdonSharp;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDKBase;
using VRC.Udon;
using Object = UnityEngine.Object;
using VRCStation = VRC.SDK3.Components.VRCStation;

namespace Yakimannzyuu.YakimaTank.Editor
{
    public sealed class SetupResult
    {
        public bool Succeeded;
        public string OutputPath;
        public string Error;

        /// <summary>途中で失敗し、控えから前の成果物に戻した。</summary>
        public bool RestoredPrevious;

        public readonly List<SetupDiagnostic> Diagnostics = new List<SetupDiagnostic>();
        public readonly List<string> Created = new List<string>();
        public readonly List<string> Updated = new List<string>();
        public readonly List<string> Removed = new List<string>();

        /// <summary>旧出力への明示上書きが要るため、通常の生成では書き込まなかった（2C-2）。</summary>
        public bool RequiresExplicitOverwrite;

        /// <summary>復元できなかった対象と理由（退避先を含む）。空でなければ部分復元で、成功ではない。</summary>
        public readonly List<string> RestoreErrors = new List<string>();
    }

    /// <summary>
    /// 旧出力（この設定との対応が未記録の生成物）への、今回限りの明示上書きの確認（2C-2、RF-10）。
    /// 対象（パス・GUID・中身）・変更予定・確認画面に示した配置と未確認の範囲を <see cref="Context"/> に、
    /// 設定の値を項目ごとに <see cref="Fields"/> に控え、確認後に変わっていたら生成側で書き込まずに止める。
    /// 使い回しはできない（成功後は対応が記録され、次回は通常の再生成になる）。
    /// </summary>
    public sealed class YakimaTankOverwriteConfirmation
    {
        internal YakimaTankOverwriteConfirmation(string outputPath, string summary, string context,
            IReadOnlyDictionary<string, string> fields)
        {
            OutputPath = outputPath;
            Summary = summary;
            Context = context;
            Fields = fields;
        }

        /// <summary>上書きする旧出力のパス。</summary>
        public string OutputPath { get; }

        /// <summary>確認で示す内容（対象・関連素材・参照する配置・未確認の範囲）。</summary>
        public string Summary { get; }

        /// <summary>確認時点の対象と計画の指紋。</summary>
        internal string Context { get; }

        /// <summary>確認時点の設定の項目ごとの値（参照は GlobalObjectId、数値はビット列で表す）。</summary>
        internal IReadOnlyDictionary<string, string> Fields { get; }
    }

    /// <summary>
    /// 設定アセットから車両の Prefab を作る共通の処理（ADR 0008）。セットアップウィンドウと AI の連携は、どちらもここを呼ぶ。
    /// 元のモデルは入れ子の Prefab にして変えない。出力 Prefab はその場で更新し、GUID と中のオブジェクトを保つ。
    /// </summary>
    public static class YakimaTankSetupService
    {
        public const string ModelName = "Model";
        public const string CollidersName = "Colliders";
        public const string BodyColliderName = "Body";
        public const string WheelsName = "Wheels";
        public const string ControlsName = "Controls";
        public const string BoardingName = "Boarding";
        public const string SeatName = "Seat";
        public const string SeatAnchorName = "YakimaTankSeatAnchor";
        public const string WeaponName = "Weapon";
        public const string MuzzleName = "YakimaTankMuzzle";

        /// <summary>砲身の下で、名前にこれを含む GameObject を、元のモデルの砲口の印として探す（大文字と小文字は区別しない）。</summary>
        public const string MuzzleMarker = "Muzzle";
        public const string ShellsName = "Shells";
        public const string HitboxName = "Hitbox";
        public const string TurretHitboxName = "YakimaTankTurretHitbox";
        public const string ShellMaterialName = "YakimaTankShell.mat";
        public const string HealthBarName = "HealthBar";
        public const string HealthBackName = "Back";
        public const string HealthFillName = "Fill";
        public const string HealthFillBarName = "Bar";
        public const string HealthBackMaterialName = "YakimaTankHealthBack.mat";
        public const string HealthFillMaterialName = "YakimaTankHealthFill.mat";
        public const string EffectsName = "Effects";
        public const string EngineSoundName = "EngineSound";

        /// <summary>戦闘の演出（#15）の置き場所と複製の名前。砲身の下に置く物は、名前に <see cref="MuzzleMarker"/> を含めない。</summary>
        public const string FireEffectsName = "FireEffects";
        public const string FlashName = "Flash";
        public const string FireSoundName = "FireSound";
        public const string ImpactsName = "Impacts";
        public const string ImpactName = "Impact";
        public const string DestroyedEffectName = "DestroyedEffect";
        public const string DestroyedBurstName = "DestroyedBurst";

        /// <summary>生成の結果（作った・変えたもの）に書く、ルートの履帯の表示用 Animator の名前。</summary>
        public const string TrackAnimatorName = "Animator（履帯の表示）";

        /// <summary>HP のバーを置く高さ（モデルの上端からの m、仕様書 0.6.0 の 1.7）と、バーの幅・高さ・厚さ（m）。</summary>
        public const float HealthBarClearance = 0.6f;
        public const float HealthBarWidth = 1.2f;
        public const float HealthBarHeight = 0.12f;
        public const float HealthBarDepth = 0.02f;

        /// <summary>見た目の砲弾の球の直径（m）。</summary>
        public const float ShellSize = 0.2f;
        public const string BoardingText = "Ride";
        public const float WheelTargetPosition = 0.5f;

        private const int DefaultLayer = 0;


        /// <summary>テストで「保存の前」に失敗させるための口。</summary>
        internal static Action<GameObject> BeforeSaveForTests;

        /// <summary>テストで「保存の後」に失敗させ、控えから戻すことを確かめるための口。</summary>
        internal static Action<string> AfterSaveForTests;

        /// <summary>テストで「履帯の表示用の Controller を保存した後」に失敗させ、Controller と Prefab の組を前に戻すことを確かめるための口。</summary>
        internal static Action<string> AfterTrackControllerSaveForTests;

        /// <summary>テストで「控えから戻す直前」に失敗させ、復元失敗を成功扱いしないことを確かめるための口。引数は戻す対象のアセットのパス。</summary>
        internal static Action<string> BeforeRestoreForTests;

        /// <summary>
        /// 生成の実行前の計画を作る（何も書かない）。画面の生成前表示と Editor 連携の事前確認は、同じ計画を見る。
        /// 画面経由の前段（設定保存・履帯クリップ適用）も含める場合は
        /// <see cref="YakimaTankTrackClipSetup.PlanVehicle"/> を使う。
        /// </summary>
        internal static YakimaTankGenerationPlan Plan(YakimaTankSetupSettingsV0_8 settings)
        {
            return YakimaTankGenerationPlan.Create(settings);
        }

        /// <summary>
        /// 旧出力への明示上書きの確認を作る（何も書かない）。対象が旧出力でない、
        /// または診断 Error・競合で書き込めない場合は null。画面と Editor 連携は、
        /// 返った <see cref="YakimaTankOverwriteConfirmation.Summary"/> を利用者に示し、
        /// 明示操作があったときだけ確認を <see cref="Generate(YakimaTankSetupSettingsV0_8, YakimaTankOverwriteConfirmation)"/>
        /// へ渡す。取消（確認を渡さない）では書き込まない。
        /// </summary>
        public static YakimaTankOverwriteConfirmation CreateOverwriteConfirmation(
            YakimaTankSetupSettingsV0_8 settings)
        {
            YakimaTankGenerationPlan plan = Plan(settings);
            if (!plan.RequiresExplicitOverwrite || !plan.CanWriteWithExplicitOverwrite)
            {
                return null;
            }

            return new YakimaTankOverwriteConfirmation(
                plan.OutputPath, OverwriteSummary(plan), OverwriteContext(settings, plan), SettingsFingerprint(settings));
        }

        private static string OverwriteSummary(YakimaTankGenerationPlan plan)
        {
            var lines = new List<string>
            {
                $"旧出力を上書きします: {plan.OutputPath}（GUID {AssetDatabase.AssetPathToGUID(plan.OutputPath)} は維持します）",
                "更新する関連素材: " + string.Join(", ", plan.Changes
                    .Where(c => c.Target == YakimaTankGenerationTargetKind.TrackController ||
                                c.Target == YakimaTankGenerationTargetKind.Material)
                    .Select(c => c.Path)),
                "参照する配置（開いているシーン）: " +
                (plan.PlacementReferences.Count == 0 ? "なし" : string.Join(", ", plan.PlacementReferences)),
                "維持できない参照・未確認の範囲: " + string.Join("。", plan.UnconfirmedScopes)
            };
            return string.Join("\n", lines);
        }

        public static SetupResult Generate(YakimaTankSetupSettingsV0_8 settings)
        {
            return Generate(settings, null);
        }

        /// <summary>
        /// 生成する。出力先が旧出力（対応未記録の生成物）の場合は、
        /// <paramref name="confirmation"/> が確認時点の対象・設定・変更予定と一致するときだけ上書きする。
        /// 確認がない・取消・確認後の対象変更では書き込まない（RF-10）。
        /// 成功後は対応を記録し、同一設定の次回の再生成は通常更新になる。
        /// </summary>
        public static SetupResult Generate(
            YakimaTankSetupSettingsV0_8 settings, YakimaTankOverwriteConfirmation confirmation)
        {
            return Generate(settings, confirmation, YakimaTankTrackSides.None);
        }

        /// <summary>
        /// <paramref name="frontStageSides"/> は、画面経由の前段が確認の後に履帯クリップを割り当てた側。
        /// 確認との照合で、その側の履帯の項目（クリップ・対象・周期）だけを前段の意図した変更として扱う。
        /// </summary>
        internal static SetupResult Generate(
            YakimaTankSetupSettingsV0_8 settings, YakimaTankOverwriteConfirmation confirmation,
            YakimaTankTrackSides frontStageSides)
        {
            // 型と設定版は、計画より先に確かめる（RF-01）。
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(settings);
            if (unsupported != null)
            {
                var refused = new SetupResult { OutputPath = settings != null ? settings.outputPrefabPath : null, Error = unsupported };
                refused.Diagnostics.AddRange(YakimaTankSetupValidator.Validate(settings));
                return refused;
            }

            // 実行は計画駆動にする（2A-1）。可否判定は計画の CanWrite が正で、
            // 検証と競合の判定をここで二重に持たない。画面経由の前段書き込みは
            // 計画の FrontStageWrites として分けて示し、従来どおり巻き戻さない。
            YakimaTankGenerationPlan plan = Plan(settings);
            var result = new SetupResult { OutputPath = plan.OutputPath };
            result.Diagnostics.AddRange(plan.Diagnostics);
            result.RequiresExplicitOverwrite = plan.RequiresExplicitOverwrite;
            if (!plan.CanWriteWithExplicitOverwrite)
            {
                result.Error = YakimaTankSetupValidator.HasErrors(plan.Diagnostics)
                    ? "検証に Error があるので生成しません。"
                    : string.Join("; ", plan.Conflicts.Select(conflict => conflict.Message + ": " + conflict.Path));
                return result;
            }

            string overwriteError = OverwriteStopError(settings, plan, confirmation, frontStageSides);
            if (overwriteError != null)
            {
                result.Error = overwriteError;
                return result;
            }

            string path = plan.OutputPath;
            bool exists = plan.OutputExists;
            string outputGuid = exists ? AssetDatabase.AssetPathToGUID(path) : null;
            HashSet<long> preserved = exists ? PreservedObjectIds(path) : new HashSet<long>();

            // 退避・復元・再検査は一つの生成手順にまとめる（2C-1）。
            // 登録は依存順（Controller・材質 → Prefab）で、復元は逆順。
            // 履帯クリップと設定保存の前段は事前に確定したものとして巻き戻さない。
            var transaction = new YakimaTankGenerationTransaction(BeforeRestoreForTests);
            string controllerPath = YakimaTankTrackDisplay.ControllerPath(path);
            transaction.Register(controllerPath, countsAsPrevious: true);
            foreach (string materialPath in MaterialPaths(path))
            {
                transaction.Register(materialPath);
            }

            transaction.Register(path, countsAsPrevious: true);

            // 新しく作るときも、開いているシーンに一時のオブジェクトを置かない（ユーザーのシーンを未保存にしないため）。
            Scene preview = exists ? default : EditorSceneManager.NewPreviewScene();
            GameObject root = exists
                ? PrefabUtility.LoadPrefabContents(path)
                : CreateInScene(preview, Path.GetFileNameWithoutExtension(path));
            try
            {
                Build(settings, plan, root, exists, result);
                Inspect(settings, root);
                SavedWheelExpectation[] expectedWheels = ExpectSavedWheels(root);
                SavedMuzzleExpectation expectedMuzzle = ExpectSavedMuzzle(settings, root);
                BeforeSaveForTests?.Invoke(root);
                EnsureFolder(Path.GetDirectoryName(path)?.Replace('\\', '/'));
                PrefabUtility.SaveAsPrefabAsset(root, path, out bool success);
                if (!success)
                {
                    throw new InvalidOperationException("Prefab を保存できませんでした: " + path);
                }

                AfterSaveForTests?.Invoke(path);
                InspectSaved(settings, path, expectedWheels);
                InspectSavedMuzzle(path, expectedMuzzle);
                InspectPreserved(path, outputGuid, preserved);
                // 再検査が通って初めて、設定と出力の対応を確定する（RF-11）。
                YakimaTankGenerationPlan.RecordAdoption(path, settings);
                result.Succeeded = true;
                result.RequiresExplicitOverwrite = false;
                transaction.Complete();
                YakimaTankOutputRecord.Record(settings);
            }
            catch (Exception exception)
            {
                result.Error = exception.Message;
                result.Created.Clear();
                result.Updated.Clear();
                result.Removed.Clear();

                transaction.Restore(() => ReinspectRestored(path, exists, outputGuid));
                result.RestoreErrors.AddRange(transaction.RestoreErrors);
                result.RestoredPrevious = transaction.RestoreErrors.Count == 0 && transaction.RestoredAny;
                if (transaction.RestoreErrors.Count > 0)
                {
                    result.Error += " 前の成果物への復元にも失敗しました: " +
                                    string.Join("; ", transaction.RestoreErrors);
                }
            }
            finally
            {
                DeferCleanup(() =>
                {
                    if (exists)
                    {
                        PrefabUtility.UnloadPrefabContents(root);
                    }
                    else
                    {
                        Object.DestroyImmediate(root);
                        EditorSceneManager.ClosePreviewScene(preview);
                    }
                });
            }

            return result;
        }

        /// <summary>
        /// 旧出力への書き込みを止める理由。止める必要がなければ null。
        /// 確認がない場合と、確認後に旧出力・設定・変更予定が変わった場合の両方を止める。
        /// 画面経由では前段（設定保存・履帯クリップ適用）の前にこれを確かめる（RF-10）。
        /// </summary>
        internal static string OverwriteStopError(
            YakimaTankSetupSettingsV0_8 settings, YakimaTankGenerationPlan plan,
            YakimaTankOverwriteConfirmation confirmation,
            YakimaTankTrackSides frontStageSides = YakimaTankTrackSides.None)
        {
            if (confirmation == null)
            {
                return plan.RequiresExplicitOverwrite
                    ? $"出力先 {plan.OutputPath} は旧出力（この設定との対応が未記録の生成物）です。" +
                      "通常の生成では上書きしません。対象を確認した明示上書きか、別の出力先を使ってください。"
                    : null;
            }

            // 確認を渡したのに、出力が旧出力でなくなった（通常更新できる出力へ切り替わった）場合も、
            // 照合なしで通さない。確認は、確認した対象にだけ使える。
            string changed = $"確認後に旧出力 {plan.OutputPath} または設定・変更予定が変わっています。" +
                             "書き込まずに止めました。対象を再確認してください。";
            if (!plan.RequiresExplicitOverwrite || confirmation.OutputPath != plan.OutputPath ||
                confirmation.Context != OverwriteContext(settings, plan))
            {
                return changed;
            }

            // 設定は項目ごとに比べる。前段が確認の後に意図して書く側の履帯の項目だけを除く。
            IReadOnlyDictionary<string, string> current = SettingsFingerprint(settings);
            HashSet<string> frontStageFields = FrontStageFields(frontStageSides);
            bool sameFields = current.Count == confirmation.Fields.Count && current.All(pair =>
                frontStageFields.Contains(pair.Key) ||
                (confirmation.Fields.TryGetValue(pair.Key, out string before) && before == pair.Value));
            return sameFields ? null : changed;
        }

        /// <summary>前段（履帯クリップの適用）が、その側について設定に書く項目。</summary>
        private static HashSet<string> FrontStageFields(YakimaTankTrackSides sides)
        {
            var fields = new HashSet<string>(StringComparer.Ordinal);
            if ((sides & YakimaTankTrackSides.Left) != 0)
            {
                fields.Add(nameof(YakimaTankSetupSettingsV0_8.leftTrackClip));
                fields.Add(nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget));
                fields.Add(nameof(YakimaTankSetupSettingsV0_8.leftTrackCycleMeters));
            }

            if ((sides & YakimaTankTrackSides.Right) != 0)
            {
                fields.Add(nameof(YakimaTankSetupSettingsV0_8.rightTrackClip));
                fields.Add(nameof(YakimaTankSetupSettingsV0_8.rightTrackTarget));
                fields.Add(nameof(YakimaTankSetupSettingsV0_8.rightTrackCycleMeters));
            }

            return fields;
        }

        /// <summary>
        /// 明示上書きの対象と計画の指紋。対象（パス・GUID・中身）・表示用 Controller・変更予定と、
        /// 確認画面に示した配置・未確認の範囲、設定アセットの同一性を束ねる。
        /// </summary>
        private static string OverwriteContext(
            YakimaTankSetupSettingsV0_8 settings, YakimaTankGenerationPlan plan)
        {
            var builder = new StringBuilder();
            builder.Append(plan.OutputPath).Append('\n');
            builder.Append(AssetDatabase.AssetPathToGUID(plan.OutputPath)).Append('\n');
            builder.Append(FileHash(plan.OutputPath)).Append('\n');
            builder.Append(FileHash(plan.OutputPath + ".meta")).Append('\n');
            builder.Append(YakimaTankTrackDisplay.ControllerPath(plan.OutputPath)).Append('\n');
            builder.Append(FileHash(YakimaTankTrackDisplay.ControllerPath(plan.OutputPath))).Append('\n');
            foreach (YakimaTankGenerationChange change in plan.Changes)
            {
                builder.Append("Change ").Append(change).Append('\n');
            }

            foreach (string reference in plan.PlacementReferences)
            {
                builder.Append("Placement ").Append(reference).Append('\n');
            }

            foreach (string scope in plan.UnconfirmedScopes)
            {
                builder.Append("Unconfirmed ").Append(scope).Append('\n');
            }

            // 設定アセット自体の同一性（対応の記録先）。
            string settingsPath = AssetDatabase.GetAssetPath(settings);
            builder.Append(settingsPath).Append('\n');
            builder.Append(AssetDatabase.AssetPathToGUID(settingsPath)).Append('\n');
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(builder.ToString()));
                return string.Concat(hash.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            }
        }

        /// <summary><see cref="FileHash"/> が、ファイルがないときに返す値。</summary>
        internal const string MissingFile = "missing";

        internal static string FileHash(string assetPath)
        {
            string fullPath = Path.GetFullPath(assetPath);
            if (!File.Exists(fullPath))
            {
                return MissingFile;
            }

            // Unity がメタ情報などを書く最中でも妨げないよう、書き込みと削除を共有して読む。
            using (SHA256 sha = SHA256.Create())
            using (var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            {
                return string.Concat(sha.ComputeHash(stream)
                    .Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            }
        }

        /// <summary>
        /// 設定の項目ごとの値（明示上書きの照合用）。保存される項目をすべて含め、除外しない。
        /// 前段が意図して書く項目は、照合する側（<see cref="OverwriteStopError"/>）で個別に扱う。
        /// </summary>
        internal static IReadOnlyDictionary<string, string> SettingsFingerprint(YakimaTankSetupSettingsV0_8 settings)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (FieldInfo field in SerializedFields(typeof(YakimaTankSetupSettingsV0_8)))
            {
                var builder = new StringBuilder();
                AppendCanonical(builder, field.GetValue(settings), 0);
                fields.Add(field.Name, builder.ToString());
            }

            return fields;
        }

        private static IEnumerable<FieldInfo> SerializedFields(Type type)
        {
            return type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Where(field => !field.IsNotSerialized &&
                                (field.IsPublic || field.IsDefined(typeof(SerializeField), true)))
                .OrderBy(field => field.Name, StringComparer.Ordinal);
        }

        /// <summary>
        /// 値を、取り違えのない決定的な文字列にする。Unity の参照は GlobalObjectId（アセットは GUID と local file ID）で、
        /// 同じ名前の別の Transform も区別する。浮動小数はビット列で、表示の丸めで変更を見逃さない。
        /// </summary>
        private static void AppendCanonical(StringBuilder builder, object value, int depth)
        {
            if (depth > 16)
            {
                throw new InvalidOperationException("設定の入れ子が深すぎて、明示上書きの照合に使えません。");
            }

            // object 型で受けた未割り当て・破棄済みの Unity 参照は、object としての
            // null 比較を通ってしまう。Unity オブジェクトとして判定し、null と同じに扱う。
            if (value == null || (value is Object unityValue && unityValue == null))
            {
                builder.Append("null;");
                return;
            }

            switch (value)
            {
                case Object unityObject:
                    GlobalObjectId id = GlobalObjectId.GetGlobalObjectIdSlow(unityObject);
                    // 保存していない一時のオブジェクトは GlobalObjectId が空になるので、インスタンスで区別する。
                    builder.Append(id.assetGUID.Empty()
                            ? "instance:" + unityObject.GetInstanceID().ToString(CultureInfo.InvariantCulture)
                            : id.ToString())
                        .Append(';');
                    return;
                case float single:
                    builder.Append("f:")
                        .Append(BitConverter.ToInt32(BitConverter.GetBytes(single), 0).ToString("x8", CultureInfo.InvariantCulture))
                        .Append(';');
                    return;
                case double number:
                    builder.Append("d:")
                        .Append(BitConverter.DoubleToInt64Bits(number).ToString("x16", CultureInfo.InvariantCulture))
                        .Append(';');
                    return;
                case string text:
                    builder.Append("s").Append(text.Length.ToString(CultureInfo.InvariantCulture)).Append(':')
                        .Append(text).Append(';');
                    return;
            }

            Type type = value.GetType();
            if (type.IsEnum)
            {
                builder.Append("e:").Append(Convert.ToInt64(value, CultureInfo.InvariantCulture)
                    .ToString(CultureInfo.InvariantCulture)).Append(';');
                return;
            }

            if (type.IsPrimitive)
            {
                builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append(';');
                return;
            }

            if (value is System.Collections.IEnumerable items)
            {
                builder.Append('[');
                foreach (object item in items)
                {
                    AppendCanonical(builder, item, depth + 1);
                }

                builder.Append(']');
                return;
            }

            // 構造体（Vector3 など）と、設定の中の入れ子の型は、保存される項目をたどる。
            builder.Append('{');
            foreach (FieldInfo field in SerializedFields(type))
            {
                builder.Append(field.Name).Append('=');
                AppendCanonical(builder, field.GetValue(value), depth + 1);
            }

            builder.Append('}');
        }

        /// <summary>
        /// 生成で保つべき管理外の子のオブジェクト ID（2C-3）。
        /// ルート直下で Builder の管理対象でない子の部分木を対象にする。
        /// 管理対象の中の手の追加物は未確認の範囲として計画に示す。
        /// </summary>
        private static HashSet<long> PreservedObjectIds(string path)
        {
            var managed = new HashSet<string>(
                CreateBuilders().SelectMany(builder => builder.ManagedTargets)
                    .Select(target => target.Split('/')[0]));
            managed.Add(ModelName);
            var ids = new HashSet<long>();
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
            {
                return ids;
            }

            foreach (Transform child in prefab.transform)
            {
                if (managed.Contains(child.name))
                {
                    continue;
                }

                foreach (Transform descendant in child.GetComponentsInChildren<Transform>(true))
                {
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(descendant.gameObject, out string _, out long id))
                    {
                        ids.Add(id);
                    }
                }
            }

            return ids;
        }

        /// <summary>保存後の GUID と管理外の子の保持を確かめる。保てなければ例外にして復元へ回す（RF-10・RF-11）。</summary>
        private static void InspectPreserved(string path, string outputGuid, HashSet<long> preserved)
        {
            if (!string.IsNullOrEmpty(outputGuid) &&
                AssetDatabase.AssetPathToGUID(path) != outputGuid)
            {
                throw new InvalidOperationException(
                    $"出力 Prefab の GUID が変わりました: {path}。別出力を案内します。");
            }

            if (preserved.Count == 0)
            {
                return;
            }

            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var present = new HashSet<long>();
            if (prefab != null)
            {
                foreach (Transform descendant in prefab.GetComponentsInChildren<Transform>(true))
                {
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(descendant.gameObject, out string _, out long id))
                    {
                        present.Add(id);
                    }
                }
            }

            if (!preserved.IsSubsetOf(present))
            {
                throw new InvalidOperationException(
                    $"管理外の子への参照を保てませんでした: {path}。前の成果物へ戻し、別出力を案内します。");
            }
        }

        /// <summary>復元後の再検査。問題があれば理由を返す（RF-11）。</summary>
        private static string ReinspectRestored(string path, bool existed, string outputGuid)
        {
            if (!existed)
            {
                return AssetDatabase.LoadMainAssetAtPath(path) == null
                    ? null
                    : $"新規作成分が残っています: {path}";
            }

            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
            {
                return $"復元した Prefab を読み直せません: {path}";
            }

            if (!string.IsNullOrEmpty(outputGuid) &&
                AssetDatabase.AssetPathToGUID(path) != outputGuid)
            {
                return $"復元した Prefab の GUID が前と違います: {path}";
            }

            return null;
        }

        private static readonly List<Action> PendingCleanups = new List<Action>();

        [InitializeOnLoadMethod]
        private static void RegisterCleanupFlush()
        {
            AssemblyReloadEvents.beforeAssemblyReload += FlushCleanups;
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode)
                {
                    FlushCleanups();
                }
            };
        }

        /// <summary>
        /// 一時のオブジェクトの片付けを遅らせる。UdonSharp は部品を足した後の処理を delayCall で行い、すぐに片付けると
        /// その処理が消えたオブジェクトに触れて例外を出す。delayCall は積んだ順に走るので、片付けを後ろに積む。
        /// ただし Play に入る前と Reload の前には必ず片付ける。残ると一時のオブジェクトが Play のシーンに出てくる。
        /// </summary>
        internal static void DeferCleanup(Action cleanup)
        {
            // 片付けごとに積む。まとめて片付けると、後から生成した分の UdonSharp の処理より先に消してしまう。
            PendingCleanups.Add(cleanup);
            EditorApplication.delayCall += () => RunCleanup(cleanup);
        }

        private static void FlushCleanups()
        {
            foreach (Action cleanup in PendingCleanups.ToList())
            {
                RunCleanup(cleanup);
            }
        }

        private static void RunCleanup(Action cleanup)
        {
            if (!PendingCleanups.Remove(cleanup))
            {
                return;
            }

            try
            {
                cleanup();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }

        /// <summary>出力先のフォルダに作る単色材質3種のパス。</summary>
        internal static string[] MaterialPaths(string outputPrefabPath)
        {
            string folder = Path.GetDirectoryName(outputPrefabPath)?.Replace(Path.DirectorySeparatorChar, '/');
            return new[] { ShellMaterialName, HealthBackMaterialName, HealthFillMaterialName }
                .Select(name => folder + "/" + name)
                .ToArray();
        }

        private static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }

        /// <summary>
        /// 生成本体を Builder 群として回し、最後に接続の共通工程を行う
        /// （2A-2〜2A-5）。6区分すべてを区分ごとの Builder が担い、移行用
        /// Builder はない。生成物の構成・記録・診断は従来どおりで、車両と
        /// 同期の接続だけが区分の並びに合わせて後段へ移っている。
        /// </summary>
        private static void Build(
            YakimaTankSetupSettingsV0_8 settings, YakimaTankGenerationPlan plan,
            GameObject root, bool updating, SetupResult result)
        {
            var context = new YakimaTankBuildContext(settings, plan, root, updating, result);
            YakimaTankBuildPipeline.Run(context, CreateBuilders());
            Connect(context);
        }

        /// <summary>生成に使う Builder 群（実行順）。テストで区分と管理対象を確認するために公開する。</summary>
        internal static IReadOnlyList<IYakimaTankBuilder> CreateBuilders()
        {
            return new IYakimaTankBuilder[]
            {
                new ModelBuilder(),
                new PhysicsAndDriveBuilder(),
                new CrewAndInputBuilder(),
                new GameFeaturesBuilder(),
                new SyncBuilder(),
                new PresentationBuilder()
            };
        }

        /// <summary>
        /// モデル区分（2A-3）。ルートの物理の土台（Rigidbody）と座席の退避を
        /// モデル差し替えより前に行う従来の順序を保ち、モデル差し替え・対応付け・
        /// 砲塔／砲身と車体の大きさの確定までを担う。
        /// </summary>
        private sealed class ModelBuilder : IYakimaTankBuilder
        {
            public IReadOnlyList<YakimaTankBuilderKind> Kinds { get; } =
                new[] { YakimaTankBuilderKind.Model };

            public IReadOnlyList<string> ManagedTargets { get; } = new[] { ModelName };

            public void Build(YakimaTankBuildContext context)
            {
                BuildModel(context);
            }
        }

        /// <summary>物理・走行区分（2A-3）。車体のコライダー、車輪、レイヤー、モデルの当たりの無効化を担う。</summary>
        private sealed class PhysicsAndDriveBuilder : IYakimaTankBuilder
        {
            public IReadOnlyList<YakimaTankBuilderKind> Kinds { get; } =
                new[] { YakimaTankBuilderKind.PhysicsAndDrive };

            public IReadOnlyList<string> ManagedTargets { get; } = new[] { CollidersName, WheelsName };

            public void Build(YakimaTankBuildContext context)
            {
                BuildPhysicsAndDrive(context);
            }
        }

        /// <summary>乗員・入力区分（2A-4）。入力部品、乗車の判定、座席を担う。</summary>
        private sealed class CrewAndInputBuilder : IYakimaTankBuilder
        {
            public IReadOnlyList<YakimaTankBuilderKind> Kinds { get; } =
                new[] { YakimaTankBuilderKind.CrewAndInput };

            public IReadOnlyList<string> ManagedTargets { get; } = new[]
            {
                ControlsName, BoardingName, SeatName, SeatAnchorName
            };

            public void Build(YakimaTankBuildContext context)
            {
                BuildCrewAndInput(context);
            }
        }

        /// <summary>ゲーム機能区分（2A-4）。武器、命中用のトリガー、HP バーを担う。</summary>
        private sealed class GameFeaturesBuilder : IYakimaTankBuilder
        {
            public IReadOnlyList<YakimaTankBuilderKind> Kinds { get; } =
                new[] { YakimaTankBuilderKind.GameFeatures };

            public IReadOnlyList<string> ManagedTargets { get; } = new[]
            {
                WeaponName, MuzzleName, HitboxName, TurretHitboxName, HealthBarName
            };

            public void Build(YakimaTankBuildContext context)
            {
                BuildGameFeatures(context);
            }
        }

        /// <summary>同期区分（2A-5）。同期部品はルートにあり、管理対象の階層はない。</summary>
        private sealed class SyncBuilder : IYakimaTankBuilder
        {
            public IReadOnlyList<YakimaTankBuilderKind> Kinds { get; } =
                new[] { YakimaTankBuilderKind.Sync };

            public IReadOnlyList<string> ManagedTargets { get; } = new string[0];

            public void Build(YakimaTankBuildContext context)
            {
                BuildSync(context);
            }
        }

        /// <summary>表示区分（2A-5）。演出と履帯表示を担う。表示は1区分のまま。</summary>
        private sealed class PresentationBuilder : IYakimaTankBuilder
        {
            public IReadOnlyList<YakimaTankBuilderKind> Kinds { get; } =
                new[] { YakimaTankBuilderKind.Presentation };

            public IReadOnlyList<string> ManagedTargets { get; } = new[]
            {
                EffectsName, TrackAnimatorName
            };

            public void Build(YakimaTankBuildContext context)
            {
                BuildPresentation(context);
            }
        }

        private static void BuildModel(YakimaTankBuildContext context)
        {
            YakimaTankSetupSettingsV0_8 settings = context.Settings;
            GameObject root = context.Root;
            SetupResult result = context.Result;
            Action<string, bool> Record = context.Record;

            GameObject model = settings.modelPrefab;
            string modelPath = AssetDatabase.GetAssetPath(model);

            Rigidbody body = root.GetComponent<Rigidbody>();
            bool bodyCreated = body == null;
            if (bodyCreated)
            {
                body = root.AddComponent<Rigidbody>();
            }

            body.mass = settings.mass;
            body.drag = 0.05f;
            body.angularDrag = 0.5f;
            body.useGravity = true;
            body.isKinematic = false;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            Record("Rigidbody", bodyCreated);

            // 座席はルートの下に置く。0.4.0 までは元のモデルの砲塔の子だったので、先にルートへ移しておく。
            // モデルを差し替えると古いモデルと一緒に消えるため。シーンからの参照と中のオブジェクトを保つ。
            YakimaTankSeat existingSeat = FindProxy<YakimaTankSeat>(root, true);
            if (existingSeat != null)
            {
                existingSeat.transform.SetParent(root.transform, true);
            }

            GameObject modelInstance = FindOrReplaceModel(root, model, result);
            bool modelCreated = modelInstance == null;
            if (modelCreated)
            {
                modelInstance = (GameObject)PrefabUtility.InstantiatePrefab(model, root.transform);
                modelInstance.name = ModelName;
            }

            // モデルのルートの回転（Blender の FBX の軸の変換など）を消さずに、補正を上から掛ける。
            Quaternion correction = Quaternion.Euler(settings.modelRotation);
            modelInstance.transform.localPosition = correction * model.transform.localPosition;
            modelInstance.transform.localRotation = correction * model.transform.localRotation;
            modelInstance.transform.localScale = model.transform.localScale;
            Record(ModelName, modelCreated);

            Dictionary<Object, Transform> lookup = BuildLookup(modelInstance, modelPath);
            Transform Resolve(Transform mapped)
            {
                if (lookup.TryGetValue(mapped, out Transform resolved))
                {
                    return resolved;
                }

                throw new InvalidOperationException("対応を、生成する Prefab の中で見つけられません: " + YakimaTankModelPaths.GetPath(mapped, model.transform));
            }

            Transform ResolveOptional(Transform mapped)
            {
                return mapped == null ? null : Resolve(mapped);
            }

            Transform[] leftShown = settings.leftWheels.Select(Resolve).ToArray();
            Transform[] rightShown = settings.rightWheels.Select(Resolve).ToArray();
            List<YakimaTankWheelSpec> left = leftShown.Select(w => Wheel(w, root.transform, settings)).ToList();
            List<YakimaTankWheelSpec> right = rightShown.Select(w => Wheel(w, root.transform, settings)).ToList();
            float wheelCenterHeight = left.Concat(right).Average(w => w.Center.y);

            // 検証で砲塔は 1 組だけと決まっている。今の版の生成は要素 0 だけを使う。
            YakimaTankTurretEntry mappedTurret = settings.FirstTurret;
            Transform turret = mappedTurret?.turret == null ? null : Resolve(mappedTurret.turret);
            Transform barrel = mappedTurret?.barrel == null ? null : Resolve(mappedTurret.barrel);

            // 子（砲塔・砲身）を含めると、砲身の分だけ前に見えない箱が張り出すので、車体自身のメッシュから作る。
            // 車体自身にメッシュがなければ子から求めるが、そのときも砲塔と砲身の階層は除く。
            if (!YakimaTankBounds.TryGetOwnBounds(Resolve(settings.body), root.transform, out Bounds bodyBounds, turret, barrel))
            {
                throw new InvalidOperationException("砲塔と砲身を除くと車体にメッシュがないので、車体のコライダーの大きさを決められません。");
            }

            Bounds box = YakimaTankSetupMath.BodyColliderBounds(bodyBounds, wheelCenterHeight);
            context.Body = body;
            context.ExistingSeat = existingSeat;
            context.ModelInstance = modelInstance;
            context.Lookup = lookup;
            context.Resolve = Resolve;
            context.ResolveOptional = ResolveOptional;
            context.LeftShown = leftShown;
            context.RightShown = rightShown;
            context.LeftWheels = left;
            context.RightWheels = right;
            context.WheelCenterHeight = wheelCenterHeight;
            context.Turret = turret;
            context.Barrel = barrel;
            context.BodyBounds = bodyBounds;
            context.Box = box;
        }

        private static void BuildPhysicsAndDrive(YakimaTankBuildContext context)
        {
            YakimaTankSetupSettingsV0_8 settings = context.Settings;
            GameObject root = context.Root;
            bool updating = context.Updating;
            SetupResult result = context.Result;
            Action<string, bool> Record = context.Record;

            Bounds box = context.Box;
            GameObject modelInstance = context.ModelInstance;
            Transform barrel = context.Barrel;
            List<YakimaTankWheelSpec> left = context.LeftWheels;
            List<YakimaTankWheelSpec> right = context.RightWheels;

            Transform colliders = EnsureChild(root.transform, CollidersName, out bool collidersCreated);
            Transform bodyColliderTransform = EnsureChild(colliders, BodyColliderName, out bool bodyColliderCreated);
            BoxCollider boxCollider = bodyColliderTransform.GetComponent<BoxCollider>();
            if (boxCollider == null)
            {
                boxCollider = bodyColliderTransform.gameObject.AddComponent<BoxCollider>();
            }

            boxCollider.center = box.center;
            boxCollider.size = box.size;
            Record(CollidersName + "/" + BodyColliderName, collidersCreated || bodyColliderCreated);

            YakimaTankVehicle vehicle = FindVehicleProxy(root);
            bool vehicleCreated = vehicle == null;
            if (vehicleCreated)
            {
                vehicle = UdonSharpUndo.AddComponent<YakimaTankVehicle>(root);
            }

            // 同期はルート（所有権の単位）に置く。車両の Udon も同じ GameObject にあるので、どちらも Manual にそろえてある。
            YakimaTankVehicleSync sync = FindOrAdd<YakimaTankVehicleSync>(root, out bool syncCreated);

            Transform wheels = EnsureChild(root.transform, WheelsName, out _);
            int total = left.Count + right.Count;
            float spring = settings.suspensionSpring > 0f
                ? settings.suspensionSpring
                : YakimaTankSetupMath.AutoSuspensionSpring(settings.mass, total, settings.suspensionDistance);
            float damper = settings.suspensionDamper > 0f
                ? settings.suspensionDamper
                : YakimaTankSetupMath.AutoSuspensionDamper(spring, settings.mass, total);
            WheelCollider[] leftColliders = ReconcileWheels(vehicle.leftWheels, left, "L", wheels, root.transform, settings, spring, damper, updating, result);
            WheelCollider[] rightColliders = ReconcileWheels(vehicle.rightWheels, right, "R", wheels, root.transform, settings, spring, damper, updating, result);

            // 戦車とプレイヤーの当たりを外す。プレイヤーは戦車をすり抜け、戦車はプレイヤーに乗り上げない。壁・地面とは当たる。
            int walkthrough = YakimaTankSetupValidator.FindLayer(YakimaTankSetupValidator.WalkthroughLayer);
            if (walkthrough < 0)
            {
                throw new InvalidOperationException($"レイヤー {YakimaTankSetupValidator.WalkthroughLayer} がありません。");
            }

            foreach (Transform solid in new[] { colliders, bodyColliderTransform, wheels }.Concat(leftColliders.Concat(rightColliders).Select(w => w.transform)))
            {
                solid.gameObject.layer = walkthrough;
            }

            DisableSolidModelColliders(modelInstance, GeneratedMuzzle(barrel), Record);

            context.BoxCollider = boxCollider;
            context.Vehicle = vehicle;
            context.VehicleCreated = vehicleCreated;
            context.Sync = sync;
            context.SyncCreated = syncCreated;
            context.LeftColliders = leftColliders;
            context.RightColliders = rightColliders;
        }

        /// <summary>乗員・入力区分（2A-4）。入力部品、乗車の判定、座席と位置の参照を担う。</summary>
        private static void BuildCrewAndInput(YakimaTankBuildContext context)
        {
            YakimaTankSetupSettingsV0_8 settings = context.Settings;
            GameObject root = context.Root;
            Action<string, bool> Record = context.Record;

            GameObject modelInstance = context.ModelInstance;
            Transform turret = context.Turret;
            Transform barrel = context.Barrel;
            Bounds box = context.Box;
            YakimaTankVehicle vehicle = context.Vehicle;
            YakimaTankSeat existingSeat = context.ExistingSeat;

            // 入力と共通操作値はルートに置かない。車両の Udon を同期させるとき（0.3.0 で Manual）に、
            // 同期しないこれらと同じ GameObject で同期の方式が混ざり、VRChat の同期が正しく働かないことがあるため。
            Transform controls = EnsureChild(root.transform, ControlsName, out bool controlsCreated);
            YakimaTankControlState control = FindOrAdd<YakimaTankControlState>(controls.gameObject, out bool controlCreated);
            YakimaTankDesktopInput desktop = FindOrAdd<YakimaTankDesktopInput>(controls.gameObject, out bool desktopCreated);
            YakimaTankVRInput vr = FindOrAdd<YakimaTankVRInput>(controls.gameObject, out bool vrCreated);
            desktop.control = control;
            desktop.vehicleBody = root.transform;
            vr.control = control;
            vr.vehicleBody = root.transform;
            YakimaTankRuntimeValues.WriteToProxy(settings, vr);
            Record(ControlsName, controlsCreated || controlCreated || desktopCreated || vrCreated);

            // 乗車の判定は車体のコライダーを囲み、高さはモデル全体まで。Interact できるように、プレイヤーの当たりが残る Default のトリガーにする。
            // 前の生成が砲口の下に置いた演出の複製は、元のモデルではないので除く。生成し直すたびに範囲が変わらないように。
            if (!YakimaTankBounds.TryGetBounds(modelInstance.transform, root.transform.worldToLocalMatrix, out Bounds modelBounds, GeneratedMuzzle(barrel)))
            {
                throw new InvalidOperationException("元のモデルにメッシュがないので、乗車の判定の大きさを決められません。");
            }

            Transform boardingTransform = EnsureChild(root.transform, BoardingName, out bool boardingCreated);
            boardingTransform.gameObject.layer = DefaultLayer;
            BoxCollider area = boardingTransform.GetComponent<BoxCollider>();
            if (area == null)
            {
                area = boardingTransform.gameObject.AddComponent<BoxCollider>();
            }

            area.isTrigger = true;
            area.enabled = true;
            Bounds areaBounds = YakimaTankSetupMath.BoardingAreaBounds(box, modelBounds);
            area.center = areaBounds.center;
            area.size = areaBounds.size;
            YakimaTankBoarding boarding = FindOrAdd<YakimaTankBoarding>(boardingTransform.gameObject, out bool boardingUdonCreated);
            Record(BoardingName, boardingCreated || boardingUdonCreated);

            // 座席は車体（ルート）の下に置き、砲塔の下の位置の参照に付いて行かせる（仕様書 0.5.0 の 1.1）。
            // 砲塔の子にしない。砲塔と一緒に回ると、車体から見た頭と手の入力に回転が返り、回り続けるため。
            bool seatCreated = existingSeat == null;
            Transform seatTransform = seatCreated ? CreateChild(root.transform, SeatName).transform : existingSeat.transform;
            seatTransform.SetParent(root.transform, false);
            seatTransform.name = SeatName;
            seatTransform.localRotation = Quaternion.identity;
            seatTransform.localScale = Vector3.one;
            Transform anchor = EnsureChild(turret, SeatAnchorName, out bool anchorCreated);
            if (existingSeat != null && existingSeat.seatAnchor != null && existingSeat.seatAnchor != anchor &&
                !PrefabUtility.IsPartOfPrefabInstance(existingSeat.seatAnchor.gameObject))
            {
                // 前の生成の位置の参照（名前や砲塔が変わった物）を残さない。
                Object.DestroyImmediate(existingSeat.seatAnchor.gameObject);
            }

            anchor.localPosition = SeatBasePosition(turret, root.transform, barrel);
            anchor.rotation = root.transform.rotation;
            anchor.localScale = Vector3.one;
            Record(SeatAnchorName, anchorCreated);
            VRCStation station = seatTransform.GetComponent<VRCStation>();
            if (station == null)
            {
                station = seatTransform.gameObject.AddComponent<VRCStation>();
            }

            station.PlayerMobility = VRC.SDKBase.VRCStation.Mobility.ImmobilizeForVehicle;
            station.seated = true;
            // 標準の降り方のままだと、運転の W・A・S・D（VR はスティック）でも降りてしまう。降りる入力は座席の Udon が受ける。
            station.disableStationExit = true;
            station.stationEnterPlayerLocation = seatTransform;
            station.stationExitPlayerLocation = seatTransform;
            YakimaTankSeat seat = existingSeat != null ? existingSeat : FindOrAdd<YakimaTankSeat>(seatTransform.gameObject, out _);
            seat.station = station;
            seat.boarding = boarding;
            seat.vehicle = vehicle;
            seat.control = control;
            seat.desktopInput = desktop;
            seat.vrInput = vr;
            seat.seatAnchor = anchor;
            YakimaTankRuntimeValues.WriteToProxy(settings, seat);
            seatTransform.position = anchor.position + anchor.rotation * settings.seatOffset;
            Record(SeatName, seatCreated);

            boarding.seat = seat;
            boarding.area = area;
            context.Control = control;
            context.DesktopInput = desktop;
            context.VrInput = vr;
            context.Boarding = boarding;
            context.Seat = seat;
            context.ModelBounds = modelBounds;

            // 車両と同期の部品は物理・走行区分で作ってある。記録は従来の位置
            // （座席の後）で付け、接続は同期区分と共通工程で行う。
            Record(nameof(YakimaTankVehicle), context.VehicleCreated);
            Record(nameof(YakimaTankVehicleSync), context.SyncCreated);
        }

        /// <summary>ゲーム機能区分（2A-4）。武器、命中用のトリガー、生存の状態と HP バーを担う。</summary>
        private static void BuildGameFeatures(YakimaTankBuildContext context)
        {
            YakimaTankSetupSettingsV0_8 settings = context.Settings;
            GameObject root = context.Root;
            Action<string, bool> Record = context.Record;

            Transform turret = context.Turret;
            Transform barrel = context.Barrel;
            Bounds box = context.Box;
            Bounds modelBounds = context.ModelBounds;
            YakimaTankVehicle vehicle = context.Vehicle;
            YakimaTankVehicleSync sync = context.Sync;
            YakimaTankSeat seat = context.Seat;
            YakimaTankControlState control = context.Control;

            Transform assignedMuzzle = context.ResolveOptional(settings.FirstTurret.muzzle);
            YakimaTankWeaponSync weapon = BuildWeapon(settings, root.transform, turret, barrel, assignedMuzzle, sync, seat, control, Record, out YakimaTankShell[] shells);
            seat.weapon = weapon;
            sync.weapon = weapon;
            YakimaTankHitbox[] hitboxes = BuildHitboxes(root.transform, turret, barrel, box, modelBounds, sync, Record);

            // 生存の状態は車体の領域なので、ルート（車体の所有権の単位）に置く（仕様書 0.6.0 の 1.1）。
            YakimaTankLife life = FindOrAdd<YakimaTankLife>(root, out bool lifeCreated);
            YakimaTankRuntimeValues.WriteToProxy(settings, life);
            life.vehicle = vehicle;
            life.vehicleSync = sync;
            life.seat = seat;
            life.weapon = weapon;
            BuildHealthBar(settings, root.transform, modelBounds, life, Record);
            vehicle.life = life;
            seat.life = life;
            weapon.life = life;
            foreach (YakimaTankHitbox hitbox in hitboxes)
            {
                hitbox.life = life;
            }

            Record(nameof(YakimaTankLife), lifeCreated);
            context.Weapon = weapon;
            context.Shells = shells;
            context.Hitboxes = hitboxes;
            context.Life = life;
        }

        /// <summary>同期区分（2A-5、3C-2で形式3）。同期部品への値と参照の接続を担う。部品自体はルートに物理・走行区分で作ってあるため、管理対象の階層はない。</summary>
        private static void BuildSync(YakimaTankBuildContext context)
        {
            YakimaTankSetupSettingsV0_8 settings = context.Settings;

            BoxCollider boxCollider = context.BoxCollider;
            Rigidbody body = context.Body;
            YakimaTankVehicle vehicle = context.Vehicle;
            YakimaTankVehicleSync sync = context.Sync;
            YakimaTankSeat seat = context.Seat;
            WheelCollider[] leftColliders = context.LeftColliders;
            WheelCollider[] rightColliders = context.RightColliders;

            YakimaTankRuntimeValues.WriteToProxy(settings, sync);
            ResetSyncedInitialValues(sync, context.Weapon, context.Life);
            sync.vehicle = vehicle;
            sync.seat = seat;
            sync.body = body;
            sync.halfTrackWidth = HalfTrackWidth(context.LeftWheels, context.RightWheels);
            sync.physicsColliders = new Collider[] { boxCollider }.Concat(leftColliders).Concat(rightColliders).ToArray();
            sync.bodyCollider = boxCollider;
            seat.sync = sync;
        }

        /// <summary>
        /// 同期変数の初期値を、宣言どおりに戻す。既存 Prefab のその場更新では、proxy が
        /// 旧 Prefab に保存された同期値を保持したまま接続工程で裏の Udon へ写し戻されるため、
        /// 旧形式の syncFormat や前回の状態が残る（形式3への切替で保存後検査に落ちた）。
        /// 新規生成でも同じ初期値になるので、更新かどうかによらず毎回戻す。
        /// </summary>
        private static void ResetSyncedInitialValues(
            YakimaTankVehicleSync sync, YakimaTankWeaponSync weapon, YakimaTankLife life)
        {
            sync.syncFormat = YakimaTankVehicleSync.SyncFormat;
            sync.syncEpoch = 0;
            sync.syncPosition = Vector3.zero;
            sync.syncRotation = Quaternion.identity;
            sync.syncVelocity = Vector3.zero;
            sync.syncAngularVelocity = Vector3.zero;
            sync.syncStopped = false;
            sync.syncDriver = YakimaTankVehicleSync.NoPlayer;
            sync.syncSender = YakimaTankVehicleSync.NoPlayer;
            sync.syncResetApplied = YakimaTankResetController.Unknown;
            sync.syncThrottle = 0f;
            sync.syncSteer = 0f;
            sync.syncBrake = 0f;
            sync.syncEngineRpm = 0f;

            weapon.syncFormat = YakimaTankWeaponSync.SyncFormat;
            weapon.syncYaw = 0f;
            weapon.syncPitch = 0f;
            weapon.syncLoaded = true;
            weapon.syncFireNumber = 0;
            weapon.syncFirePosition = Vector3.zero;
            weapon.syncFireDirection = Vector3.zero;
            weapon.syncResetApplied = YakimaTankResetController.Unknown;

            life.syncFormat = YakimaTankLife.SyncFormat;
            life.syncHealth = -1;
            life.syncRespawnGeneration = 0;
            life.syncHitPlayers = new int[0];
            life.syncHitNumbers = new int[0];
            life.syncResetApplied = YakimaTankResetController.Unknown;
        }

        /// <summary>表示区分（2A-5）。走行の演出、履帯表示、戦闘の演出とエンジン音を担う。表示は1区分のまま（履帯表示と演出は分けていない）。</summary>
        private static void BuildPresentation(YakimaTankBuildContext context)
        {
            YakimaTankSetupSettingsV0_8 settings = context.Settings;
            GameObject root = context.Root;
            SetupResult result = context.Result;
            Action<string, bool> Record = context.Record;

            GameObject modelInstance = context.ModelInstance;
            Dictionary<Object, Transform> lookup = context.Lookup;
            Func<Transform, Transform> ResolveOptional = context.ResolveOptional;
            Transform[] leftShown = context.LeftShown;
            Transform[] rightShown = context.RightShown;
            List<YakimaTankWheelSpec> left = context.LeftWheels;
            List<YakimaTankWheelSpec> right = context.RightWheels;
            Bounds box = context.Box;
            YakimaTankVehicleSync sync = context.Sync;
            YakimaTankWeaponSync weapon = context.Weapon;
            YakimaTankLife life = context.Life;

            Transform[] leftExtra = (settings.leftExtraWheels ?? new Transform[0]).Select(ResolveOptional).ToArray();
            Transform[] rightExtra = (settings.rightExtraWheels ?? new Transform[0]).Select(ResolveOptional).ToArray();
            YakimaTankVehicleEffects effects = BuildEffects(settings, root.transform, box.center, sync, life, leftShown, left, context.LeftColliders, rightShown, right, context.RightColliders, leftExtra, rightExtra, Record);
            BuildTrackDisplay(settings, root, modelInstance.transform, lookup, effects, result, Record);
            BuildCombatEffects(settings, box.center, weapon, effects, result, Record);
            weapon.effects = effects;
            life.effects = effects;
            context.Effects = effects;
        }

        /// <summary>接続の共通工程（2A-5）。Builder 群が BuildContext に集めた参照を相互接続し、Udon へ写して同期方式をそろえる。検査は保存前の Inspect と保存後の InspectSaved が担う。</summary>
        private static void Connect(YakimaTankBuildContext context)
        {
            YakimaTankSetupSettingsV0_8 settings = context.Settings;
            Bounds box = context.Box;
            float wheelCenterHeight = context.WheelCenterHeight;
            Rigidbody body = context.Body;
            YakimaTankVehicle vehicle = context.Vehicle;
            YakimaTankVehicleSync sync = context.Sync;
            WheelCollider[] leftColliders = context.LeftColliders;
            WheelCollider[] rightColliders = context.RightColliders;
            YakimaTankControlState control = context.Control;
            YakimaTankDesktopInput desktop = context.DesktopInput;
            YakimaTankVRInput vr = context.VrInput;
            YakimaTankBoarding boarding = context.Boarding;
            YakimaTankSeat seat = context.Seat;
            YakimaTankWeaponSync weapon = context.Weapon;
            YakimaTankShell[] shells = context.Shells;
            YakimaTankHitbox[] hitboxes = context.Hitboxes;
            YakimaTankLife life = context.Life;
            YakimaTankVehicleEffects effects = context.Effects;

            YakimaTankRuntimeValues.WriteToProxy(settings, vehicle);
            vehicle.baseCenterOfMass = new Vector3(box.center.x, wheelCenterHeight, box.center.z);
            vehicle.body = body;
            vehicle.leftWheels = leftColliders;
            vehicle.rightWheels = rightColliders;
            vehicle.applyOnStart = true;
            vehicle.control = control;
            vehicle.sync = sync;

            foreach (UdonSharpBehaviour proxy in new UdonSharpBehaviour[] { vehicle, sync, life, control, desktop, vr, boarding, seat, weapon, effects }.Concat(shells).Concat(hitboxes))
            {
                UdonSharpEditorUtility.CopyProxyToUdon(proxy);
                ApplySyncMethod(proxy);
            }

            UdonSharpEditorUtility.GetBackingUdonBehaviour(boarding).interactText = BoardingText;
        }

        /// <summary>
        /// 走行の演出（ルートの子の Effects、同期しない。基本演出 SPEC の FX-DRV-01・FX-WHL-01・FX-ENG-01）。
        /// ルートに置かない。ルートの Manual の Udon と同じ GameObject に置くと、同期の方式が混ざるため。
        /// 輪は生成したモデルの中の表示の Transform で、WheelCollider は回さない。輪の初期の向きは渡さない（演出の Udon が最初に回す前に読む）。
        /// bodyCenter は車体のコライダーの中心（ルートの座標）で、エンジンの音源を置く。
        /// </summary>
        private static YakimaTankVehicleEffects BuildEffects(YakimaTankSetupSettingsV0_8 settings, Transform root, Vector3 bodyCenter, YakimaTankVehicleSync sync, YakimaTankLife life,
            Transform[] leftWheels, List<YakimaTankWheelSpec> left, WheelCollider[] leftColliders, Transform[] rightWheels, List<YakimaTankWheelSpec> right, WheelCollider[] rightColliders, Transform[] leftExtra, Transform[] rightExtra,
            Action<string, bool> record)
        {
            Transform effectsTransform = EnsureChild(root, EffectsName, out bool effectsObjectCreated);
            effectsTransform.localPosition = Vector3.zero;
            effectsTransform.localRotation = Quaternion.identity;
            effectsTransform.localScale = Vector3.one;
            YakimaTankVehicleEffects effects = FindOrAdd<YakimaTankVehicleEffects>(effectsTransform.gameObject, out bool effectsCreated);
            YakimaTankRuntimeValues.WriteToProxy(settings, effects);
            effects.root = root;
            effects.vehicleSync = sync;
            effects.life = life;
            effects.engineSource = BuildEngineSound(settings, effectsTransform, bodyCenter, record);
            effects.halfTrackWidth = HalfTrackWidth(left, right);
            effects.leftRoadWheels = leftWheels;
            effects.leftRoadWheelRadii = left.Select(w => w.Radius).ToArray();
            effects.rightRoadWheels = rightWheels;
            effects.rightRoadWheelRadii = right.Select(w => w.Radius).ToArray();
            // 表示輪の上下（#41 段階1）。表示転輪と同じ添字の物理輪と基準中心、サスペンションの値、地面照会のマスクを渡す。
            effects.leftPhysicsWheels = leftColliders;
            effects.rightPhysicsWheels = rightColliders;
            effects.leftRoadWheelCenters = left.Select(w => w.Center).ToArray();
            effects.rightRoadWheelCenters = right.Select(w => w.Center).ToArray();
            effects.suspensionDistance = settings.suspensionDistance;
            effects.suspensionTargetPosition = WheelTargetPosition;
            effects.groundMask = ShellMask();
            effects.leftExtraWheels = leftExtra;
            effects.leftExtraWheelRadii = leftExtra.Select(w => ExtraWheelRadius(w, root)).ToArray();
            effects.rightExtraWheels = rightExtra;
            effects.rightExtraWheelRadii = rightExtra.Select(w => ExtraWheelRadius(w, root)).ToArray();
            record(EffectsName, effectsObjectCreated || effectsCreated);
            return effects;
        }

        /// <summary>
        /// 履帯の表示（基本演出 SPEC の FX-TRK-01・FX-OPT-01、#14 T7）。ルートに表示用 Animator を 1 個置き、出力 Prefab ごとの Controller の左右の状態に、
        /// 使える側のクリップを結線する。演出の Udon には、その Animator と、各側のレイヤーの番号（使えない側は -1）と状態のハッシュを渡す。
        /// 素材がなくても Animator と Controller は置き、Animator を無効にする。素材を付け外しして生成し直しても、生成物の形と参照を変えないため。
        /// 元のモデルの Animator と Controller には触れない。クリップがあるのに使えない側は、休ませて Warning で知らせる（詳しい診断は #16）。
        /// </summary>
        private static void BuildTrackDisplay(YakimaTankSetupSettingsV0_8 settings, GameObject root, Transform model, Dictionary<Object, Transform> lookup,
            YakimaTankVehicleEffects effects, SetupResult result, Action<string, bool> record)
        {
            YakimaTankTrackDisplay.Side Resolve(AnimationClip clip, SkinnedMeshRenderer target)
            {
                SkinnedMeshRenderer shown = null;
                bool unmapped = target != null &&
                                !(lookup.TryGetValue(target.transform, out Transform mapped) && (shown = mapped.GetComponent<SkinnedMeshRenderer>()) != null);
                return YakimaTankTrackDisplay.Resolve(clip, shown, unmapped, root.transform, model);
            }

            YakimaTankTrackDisplay.Side left = Resolve(settings.leftTrackClip, settings.leftTrackTarget);
            YakimaTankTrackDisplay.Side right = Resolve(settings.rightTrackClip, settings.rightTrackTarget);
            YakimaTankTrackDisplay.RejectShared(left, right);
            foreach ((string field, string name, YakimaTankTrackDisplay.Side side) in new[]
                     {
                         (nameof(settings.leftTrackClip), "左", left),
                         (nameof(settings.rightTrackClip), "右", right)
                     })
            {
                if (side.Clip != null && !side.Usable)
                {
                    result.Diagnostics.Add(new SetupDiagnostic
                    {
                        Severity = SetupSeverity.Warning,
                        Field = field,
                        Message = $"{name}の履帯のクリップを使えないので、{name}の履帯は動かしません。{side.Problem}"
                    });
                }
            }

            string controllerPath = YakimaTankTrackDisplay.ControllerPath(settings.outputPrefabPath);
            EnsureFolder(Path.GetDirectoryName(controllerPath)?.Replace('\\', '/'));
            AnimatorController controller = YakimaTankTrackDisplay.Write(controllerPath, left.Usable ? left.Clip : null, right.Usable ? right.Clip : null, out bool controllerCreated);
            AfterTrackControllerSaveForTests?.Invoke(controllerPath);
            record(controllerPath, controllerCreated);

            Animator animator = root.GetComponent<Animator>();
            bool animatorCreated = animator == null;
            if (animatorCreated)
            {
                animator = root.AddComponent<Animator>();
            }

            animator.runtimeAnimatorController = controller;
            animator.avatar = null;
            animator.applyRootMotion = false;
            animator.updateMode = AnimatorUpdateMode.Normal;

            // T1 で確かめた設定のまま。見えない間に止める設定は、Play で入れた位相が見え始めたときに出るかを確かめていない。
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.enabled = left.Usable || right.Usable;
            record(TrackAnimatorName, animatorCreated);

            effects.trackAnimator = animator;
            effects.leftTrackLayer = left.Usable ? YakimaTankTrackDisplay.LeftLayer : YakimaTankTrackDisplay.UnusedLayer;
            effects.leftTrackState = YakimaTankTrackDisplay.StateHash(controller, YakimaTankTrackDisplay.LeftLayer);
            effects.rightTrackLayer = right.Usable ? YakimaTankTrackDisplay.RightLayer : YakimaTankTrackDisplay.UnusedLayer;
            effects.rightTrackState = YakimaTankTrackDisplay.StateHash(controller, YakimaTankTrackDisplay.RightLayer);
        }

        /// <summary>
        /// エンジン音の音源 1 本（Effects の子の EngineSound、車体の中心。基本演出 SPEC の FX-ENG-01）。ループ・自動で鳴らさない・3D。
        /// クリップがなくても音源は置き、クリップを空にする（演出の Udon が休ませる。SPEC「クリップ未指定ならその音源は休止」）。
        /// クリップの有無で音源を足したり消したりしないのは、素材を付け外しして生成し直しても、生成物の形と参照を変えないため。
        /// </summary>
        private static AudioSource BuildEngineSound(YakimaTankSetupSettingsV0_8 settings, Transform effects, Vector3 bodyCenter, Action<string, bool> record)
        {
            Transform soundTransform = EnsureChild(effects, EngineSoundName, out bool soundObjectCreated);
            soundTransform.localPosition = bodyCenter;
            soundTransform.localRotation = Quaternion.identity;
            soundTransform.localScale = Vector3.one;
            AudioSource source = soundTransform.GetComponent<AudioSource>();
            bool sourceCreated = source == null;
            if (sourceCreated)
            {
                source = soundTransform.gameObject.AddComponent<AudioSource>();
            }

            source.clip = settings.engineLoopClip;
            source.loop = true;
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            record(EffectsName + "/" + EngineSoundName, soundObjectCreated || sourceCreated);
            return source;
        }

        /// <summary>
        /// 戦闘の演出の複製と発射音の音源（#15 SPEC 1.5、FX-PFB-01・FX-OPT-01）。素材のある物だけを置き、複製はどれも初期は無効にする。
        /// 閃光と発射音は砲口の子の FireEffects、着弾は Effects の子の Impacts に砲弾と同じ数、破壊中と破壊の瞬間は Effects の子で車体の中心に 1 つずつ。
        /// 素材のない物は置かず、前の生成の物も消す。素材が全部空なら、この処理を足す前と同じ形になる。
        /// 元の親へ戻すための参照は持たせない。車両を無効にする時は止めて参照を保ち、破棄する時に消すと決めたため（2026-12-08。実行中の扱いは S5）。
        /// </summary>
        private static void BuildCombatEffects(YakimaTankSetupSettingsV0_8 settings, Vector3 bodyCenter, YakimaTankWeaponSync weapon, YakimaTankVehicleEffects effects,
            SetupResult result, Action<string, bool> record)
        {
            // 受けた発射の姿勢には FireEffects を合わせる（S4）。ゲーム用の砲口は動かさない。
            string firePath = MuzzleName + "/" + FireEffectsName;
            Transform fire = OptionalChild(weapon.muzzle, FireEffectsName, settings.muzzleFlashPrefab != null || settings.fireClip != null, firePath, result, record);
            effects.fireEffects = fire;
            effects.muzzleFlash = fire == null ? null : Clone(fire, FlashName, settings.muzzleFlashPrefab, Vector3.zero, firePath, result, record);
            effects.fireSource = fire == null ? null : FireSound(fire, settings.fireClip, firePath, result, record);

            string impactsPath = EffectsName + "/" + ImpactsName;
            Transform impacts = OptionalChild(effects.transform, ImpactsName, settings.impactEffectPrefab != null, impactsPath, result, record);
            effects.impactContainer = impacts;
            effects.impactSlots = impacts == null
                ? new GameObject[0]
                : Enumerable.Range(0, weapon.shells.Length)
                    .Select(index => Clone(impacts, ImpactName + index, settings.impactEffectPrefab, Vector3.zero, impactsPath, result, record))
                    .ToArray();
            if (impacts != null)
            {
                // 砲弾が減ったときの余りの複製を残さない。Impacts の中は生成だけが置く。
                foreach (Transform extra in impacts.Cast<Transform>().Where(t => !effects.impactSlots.Contains(t.gameObject)).ToList())
                {
                    result.Removed.Add(impactsPath + "/" + extra.name);
                    Object.DestroyImmediate(extra.gameObject);
                }
            }

            effects.destroyedEffect = Clone(effects.transform, DestroyedEffectName, settings.destroyedEffectPrefab, bodyCenter, EffectsName, result, record);
            effects.destroyedBurst = Clone(effects.transform, DestroyedBurstName, settings.destroyedBurstPrefab, bodyCenter, EffectsName, result, record);
        }

        /// <summary>needed なら parent の子の name を（なければ作って）親の原点に置いて返す。要らなければ前の生成の物を消して null。</summary>
        private static Transform OptionalChild(Transform parent, string name, bool needed, string path, SetupResult result, Action<string, bool> record)
        {
            if (!needed)
            {
                RemoveChild(parent, name, result, path);
                return null;
            }

            Transform child = EnsureChild(parent, name, out bool created);
            child.localPosition = Vector3.zero;
            child.localRotation = Quaternion.identity;
            child.localScale = Vector3.one;
            record(path, created);
            return child;
        }

        /// <summary>
        /// parent の子の name に、素材を入れ子の Prefab にした複製を無効で置く（素材を直せば、生成し直さなくても複製に届く）。
        /// 前の生成の同じ素材の複製は使い回して中のオブジェクトを保ち、違う素材の複製と、素材がないときの複製は消す。向きは親にそろえ、大きさは素材のまま。
        /// </summary>
        private static GameObject Clone(Transform parent, string name, GameObject material, Vector3 localPosition, string folder, SetupResult result, Action<string, bool> record)
        {
            string path = folder + "/" + name;
            GameObject clone = null;
            foreach (Transform child in parent.Cast<Transform>().Where(t => t.name == name).ToList())
            {
                if (clone == null && material != null && PrefabUtility.IsAnyPrefabInstanceRoot(child.gameObject) &&
                    PrefabUtility.GetCorrespondingObjectFromSource(child.gameObject) == material)
                {
                    clone = child.gameObject;
                    continue;
                }

                result.Removed.Add(path + "（前の複製）");
                Object.DestroyImmediate(child.gameObject);
            }

            if (material == null)
            {
                return null;
            }

            bool created = clone == null;
            if (created)
            {
                clone = PrefabUtility.InstantiatePrefab(material, parent) as GameObject;
                if (clone == null)
                {
                    throw new InvalidOperationException("演出の素材を複製できません。Prefab のアセットを指定してください: " + material.name);
                }

                clone.name = name;
            }

            clone.transform.localPosition = localPosition;
            clone.transform.localRotation = Quaternion.identity;
            clone.SetActive(false);
            record(path, created);
            return clone;
        }

        /// <summary>
        /// 発射音の音源（FireEffects の子の FireSound）。3D・ループしない・自動で鳴らさない。新しい発射はこの 1 本で頭から鳴らす（S4）。
        /// エンジン音と違い、素材がなければ音源を置かない（#15 SPEC 1.5「独立の砲口3D音源は fireClip がある場合に1」）。
        /// </summary>
        private static AudioSource FireSound(Transform fire, AudioClip clip, string folder, SetupResult result, Action<string, bool> record)
        {
            string path = folder + "/" + FireSoundName;
            if (clip == null)
            {
                RemoveChild(fire, FireSoundName, result, path);
                return null;
            }

            Transform soundTransform = EnsureChild(fire, FireSoundName, out bool soundObjectCreated);
            soundTransform.localPosition = Vector3.zero;
            soundTransform.localRotation = Quaternion.identity;
            soundTransform.localScale = Vector3.one;
            AudioSource source = soundTransform.GetComponent<AudioSource>();
            bool sourceCreated = source == null;
            if (sourceCreated)
            {
                source = soundTransform.gameObject.AddComponent<AudioSource>();
            }

            source.clip = clip;
            source.loop = false;
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            record(path, soundObjectCreated || sourceCreated);
            return source;
        }

        /// <summary>左右の履帯の中心の間隔の半分 b。転輪の中心（車両のルートの座標）だけから求め、回すだけの輪は入れない。</summary>
        private static float HalfTrackWidth(IEnumerable<YakimaTankWheelSpec> left, IEnumerable<YakimaTankWheelSpec> right)
        {
            return YakimaTankVehicleEffects.HalfTrackWidth(left.Select(w => w.Center.x).ToArray(), right.Select(w => w.Center.x).ToArray());
        }

        /// <summary>
        /// 回すだけの輪の半径。その輪のメッシュの範囲から求め、設定の手動の半径（wheelRadius）は使わない。起動輪・誘導輪は転輪と大きさが違うため。
        /// メッシュがなければ 0 にして、演出の Udon がその輪だけを回さない（生成は止めない。診断は #16）。
        /// </summary>
        private static float ExtraWheelRadius(Transform wheel, Transform root)
        {
            return wheel != null && YakimaTankBounds.TryGetLocalBounds(wheel, root, out Bounds bounds) ? YakimaTankSetupMath.WheelRadiusFromBounds(bounds) : 0f;
        }

        /// <summary>
        /// 武器の領域（ルートの子の Weapon）。所有権を車体と分けるため、ルートとは別の GameObject に置く（仕様書 0.5.0 の 1.1）。
        /// 砲塔の左右の軸と砲身の上下の軸は、車体の上と右の向きを、それぞれの親から見た向きにして解く（元のモデルは変えない）。
        /// </summary>
        private static YakimaTankWeaponSync BuildWeapon(YakimaTankSetupSettingsV0_8 settings, Transform root, Transform turret, Transform barrel, Transform assignedMuzzle,
            YakimaTankVehicleSync sync, YakimaTankSeat seat, YakimaTankControlState control, Action<string, bool> record, out YakimaTankShell[] shells)
        {
            Transform weaponTransform = EnsureChild(root, WeaponName, out bool weaponObjectCreated);
            weaponTransform.localPosition = Vector3.zero;
            weaponTransform.localRotation = Quaternion.identity;
            weaponTransform.localScale = Vector3.one;
            YakimaTankWeaponSync weapon = FindOrAdd<YakimaTankWeaponSync>(weaponTransform.gameObject, out bool weaponCreated);
            record(WeaponName, weaponObjectCreated || weaponCreated);

            Transform muzzle = EnsureChild(barrel, MuzzleName, out bool muzzleCreated);
            muzzle.position = root.TransformPoint(MuzzlePosition(barrel, assignedMuzzle, root));
            muzzle.rotation = root.rotation;
            muzzle.localScale = Vector3.one;
            record(MuzzleName, muzzleCreated);

            weapon.vehicleSync = sync;
            weapon.seat = seat;
            weapon.control = control;
            weapon.turret = turret;
            weapon.barrel = barrel;
            weapon.muzzle = muzzle;
            weapon.turretAxis = turret.parent.InverseTransformDirection(root.up).normalized;
            weapon.turretBaseRotation = turret.localRotation;
            weapon.barrelAxis = barrel.parent.InverseTransformDirection(root.right).normalized;
            weapon.barrelBaseRotation = barrel.localRotation;
            weapon.shellMask = ShellMask();
            YakimaTankRuntimeValues.WriteToProxy(settings, weapon);

            Transform container = EnsureChild(weaponTransform, ShellsName, out _);
            Material material = EnsureShellMaterial(settings.outputPrefabPath);
            Mesh sphere = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
            int count = YakimaTankSetupMath.ShellCount(settings.shellLifetime, settings.reloadTime);
            foreach (Transform extra in container.Cast<Transform>().Where(t => !PrefabUtility.IsPartOfPrefabInstance(t)).Skip(count).ToList())
            {
                Object.DestroyImmediate(extra.gameObject);
            }

            shells = new YakimaTankShell[count];
            for (int index = 0; index < count; index++)
            {
                Transform shellTransform = EnsureChild(container, "Shell" + index, out bool shellCreated);
                shellTransform.localPosition = Vector3.zero;
                shellTransform.localRotation = Quaternion.identity;
                shellTransform.localScale = Vector3.one * ShellSize;
                MeshFilter filter = shellTransform.GetComponent<MeshFilter>();
                if (filter == null)
                {
                    filter = shellTransform.gameObject.AddComponent<MeshFilter>();
                }

                filter.sharedMesh = sphere;
                MeshRenderer renderer = shellTransform.GetComponent<MeshRenderer>();
                if (renderer == null)
                {
                    renderer = shellTransform.gameObject.AddComponent<MeshRenderer>();
                }

                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.enabled = false;
                YakimaTankShell shell = FindOrAdd<YakimaTankShell>(shellTransform.gameObject, out bool shellUdonCreated);
                shell.weapon = weapon;
                shell.shellRenderer = renderer;
                shells[index] = shell;
                record(WeaponName + "/" + ShellsName + "/" + shellTransform.name, shellCreated || shellUdonCreated);
            }

            weapon.shells = shells;
            return weapon;
        }

        /// <summary>
        /// 元のモデルの砲口の印（砲身の下で、名前に Muzzle を含む GameObject）。生成が置く砲口とその下（演出の複製を含む）は除く。なければ null。
        /// ボーンで砲身を回すモデルは、メッシュが砲身の下にないので、この印で砲口を決める（仕様書 0.5.0 の 1.9）。
        /// </summary>
        public static Transform FindMuzzleMarker(Transform barrel)
        {
            // 閃光の素材の中に Muzzle を含む名前があっても、それを印にしない。生成し直すたびに砲口が複製の位置へずれるため。
            Transform generated = GeneratedMuzzle(barrel);
            return barrel == null
                ? null
                : barrel.GetComponentsInChildren<Transform>(true).FirstOrDefault(t =>
                    t != barrel && t.name != MuzzleName && (generated == null || !t.IsChildOf(generated)) &&
                    t.name.IndexOf(MuzzleMarker, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>
        /// 前の生成が砲身の子に置いた砲口（下に演出の複製がある）。元のモデルではないので、範囲・砲口の印・コライダーの扱いから除く。なければ null。
        /// </summary>
        internal static Transform GeneratedMuzzle(Transform barrel)
        {
            return barrel == null ? null : barrel.Cast<Transform>().FirstOrDefault(t => t.name == MuzzleName && !PrefabUtility.IsPartOfPrefabInstance(t));
        }

        /// <summary>砲口の位置（ルートの座標）。assigned は、生成したモデルの中の明示砲口（なければ null）。どこからも決められなければ失敗。</summary>
        private static Vector3 MuzzlePosition(Transform barrel, Transform assigned, Transform root)
        {
            Require(YakimaTankMuzzle.TryLocate(barrel, assigned, root.worldToLocalMatrix, out Vector3 position, out _),
                "砲口の指定も、砲身のメッシュも砲口の印もないので、砲口の位置を決められません。");
            return position;
        }

        /// <summary>
        /// 命中用のトリガー（仕様書 0.5.0 の 1.7）。車体の箱（ルートの下、車体のコライダーと同じ大きさ）と、砲塔の箱（砲塔の下、砲身を除く砲塔のメッシュの範囲）。
        /// 乗車の判定の箱は使い回さない。車体の幅のまま砲塔の高さまである箱なので、砲塔の横の空間に当たるため。
        /// ただし砲塔の下にメッシュがない（ボーンで回す）モデルは、砲塔の形が分からないので、車体の箱の前後・左右のまま、
        /// 高さをモデル全体の上端まで伸ばした箱をルートの下に置く（回さない）。
        /// </summary>
        private static YakimaTankHitbox[] BuildHitboxes(Transform root, Transform turret, Transform barrel, Bounds bodyBox, Bounds modelBounds, YakimaTankVehicleSync sync,
            Action<string, bool> record)
        {
            YakimaTankHitbox turretHitbox;
            if (YakimaTankBounds.TryGetOwnBounds(turret, turret, out Bounds turretBounds, barrel))
            {
                RemoveChild(root, TurretHitboxName);
                turretHitbox = Hitbox(turret, TurretHitboxName, turretBounds, sync, record);
            }
            else
            {
                RemoveChild(turret, TurretHitboxName);
                turretHitbox = Hitbox(root, TurretHitboxName, YakimaTankSetupMath.UpperHitboxBounds(bodyBox, modelBounds), sync, record);
            }

            YakimaTankHitbox[] hitboxes = { Hitbox(root, HitboxName, bodyBox, sync, record), turretHitbox };

            // 前の生成で作った命中用のトリガーのうち、今回使わなかった物（名前や置き場所が変わった物）を残さない。
            foreach (YakimaTankHitbox stale in root.GetComponentsInChildren<UdonBehaviour>(true)
                         .Where(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankHitbox))
                         .Select(b => (YakimaTankHitbox)UdonSharpEditorUtility.GetProxyBehaviour(b))
                         .Where(h => !hitboxes.Contains(h) && !PrefabUtility.IsPartOfPrefabInstance(h.gameObject))
                         .ToList())
            {
                Object.DestroyImmediate(stale.gameObject);
            }

            return hitboxes;
        }

        /// <summary>
        /// HP のバー（仕様書 0.6.0 の 1.7）。ルートの下、モデルの上端より上に置く。背景の箱と、左端を軸に左右へ縮める中身の箱。
        /// 中身は背景の手前（バーの -Z。実行中は頭の方へ -Z を向ける）に置く。コライダーは付けない（砲弾と Interact を遮らない）。
        /// 素材は同梱しない（Unity の箱と、出力先のフォルダに作る単色の材質）。
        /// </summary>
        private static void BuildHealthBar(YakimaTankSetupSettingsV0_8 settings, Transform root, Bounds modelBounds, YakimaTankLife life, Action<string, bool> record)
        {
            Transform bar = EnsureChild(root, HealthBarName, out bool barCreated);
            bar.localPosition = new Vector3(modelBounds.center.x, modelBounds.max.y + HealthBarClearance, modelBounds.center.z);
            bar.localRotation = Quaternion.identity;
            bar.localScale = Vector3.one;
            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

            Transform back = EnsureChild(bar, HealthBackName, out bool backCreated);
            back.localPosition = Vector3.zero;
            back.localRotation = Quaternion.identity;
            back.localScale = new Vector3(HealthBarWidth, HealthBarHeight, HealthBarDepth);
            Box(back, cube, EnsureColorMaterial(settings.outputPrefabPath, HealthBackMaterialName, new Color(0.1f, 0.1f, 0.1f)));

            Transform fill = EnsureChild(bar, HealthFillName, out bool fillCreated);
            fill.localPosition = new Vector3(-HealthBarWidth * 0.5f, 0f, -HealthBarDepth);
            fill.localRotation = Quaternion.identity;
            fill.localScale = Vector3.one;
            Transform fillBar = EnsureChild(fill, HealthFillBarName, out bool fillBarCreated);
            fillBar.localPosition = new Vector3(HealthBarWidth * 0.5f, 0f, 0f);
            fillBar.localRotation = Quaternion.identity;
            fillBar.localScale = new Vector3(HealthBarWidth, HealthBarHeight * 0.7f, HealthBarDepth);
            Box(fillBar, cube, EnsureColorMaterial(settings.outputPrefabPath, HealthFillMaterialName, new Color(0.2f, 0.85f, 0.3f)));

            life.healthBar = bar;
            life.healthFill = fill;
            record(HealthBarName, barCreated || backCreated || fillCreated || fillBarCreated);
        }

        private static void Box(Transform target, Mesh mesh, Material material)
        {
            MeshFilter filter = target.GetComponent<MeshFilter>();
            if (filter == null)
            {
                filter = target.gameObject.AddComponent<MeshFilter>();
            }

            filter.sharedMesh = mesh;
            MeshRenderer renderer = target.GetComponent<MeshRenderer>();
            if (renderer == null)
            {
                renderer = target.gameObject.AddComponent<MeshRenderer>();
            }

            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = true;
        }

        /// <summary>
        /// 前の生成の物を残さない（砲塔の箱の置き場所が変わったとき・演出の素材を外したとき）。result があれば消した物を path で書く。
        /// </summary>
        private static void RemoveChild(Transform parent, string name, SetupResult result = null, string path = null)
        {
            foreach (Transform child in parent.Cast<Transform>().Where(t => t.name == name && !PrefabUtility.IsPartOfPrefabInstance(t)).ToList())
            {
                result?.Removed.Add(path ?? name);
                Object.DestroyImmediate(child.gameObject);
            }
        }

        private static YakimaTankHitbox Hitbox(Transform parent, string name, Bounds bounds, YakimaTankVehicleSync sync, Action<string, bool> record)
        {
            Transform hitboxTransform = EnsureChild(parent, name, out bool created);
            hitboxTransform.localPosition = Vector3.zero;
            hitboxTransform.localRotation = Quaternion.identity;
            hitboxTransform.localScale = Vector3.one;
            hitboxTransform.gameObject.layer = DefaultLayer;
            BoxCollider collider = hitboxTransform.GetComponent<BoxCollider>();
            if (collider == null)
            {
                collider = hitboxTransform.gameObject.AddComponent<BoxCollider>();
            }

            collider.isTrigger = true;
            collider.enabled = true;
            collider.center = bounds.center;
            collider.size = bounds.size;
            YakimaTankHitbox hitbox = FindOrAdd<YakimaTankHitbox>(hitboxTransform.gameObject, out bool udonCreated);
            hitbox.vehicle = sync;
            record(name, created || udonCreated);
            return hitbox;
        }

        /// <summary>砲弾の光線のレイヤー。車両の物理の形（Walkthrough）とプレイヤーは見ない（画面によって有効・無効が違い、当たり方が変わるため）。</summary>
        internal static int ShellMask()
        {
            int mask = Physics.DefaultRaycastLayers;
            foreach (string name in new[] { YakimaTankSetupValidator.WalkthroughLayer, "Player", "PlayerLocal", "MirrorReflection" })
            {
                int layer = YakimaTankSetupValidator.FindLayer(name);
                if (layer >= 0)
                {
                    mask &= ~(1 << layer);
                }
            }

            return mask;
        }

        /// <summary>見た目の砲弾の材質。</summary>
        private static Material EnsureShellMaterial(string outputPrefabPath)
        {
            return EnsureColorMaterial(outputPrefabPath, ShellMaterialName, new Color(1f, 0.75f, 0.2f));
        }

        /// <summary>
        /// 単色の材質。パッケージは書けないことがある（VCC や git URL で入れると読むだけ）ので、出力先のフォルダに作る。
        /// もうあれば使い回す（利用者が変えた色を戻さない）。
        /// </summary>
        private static Material EnsureColorMaterial(string outputPrefabPath, string name, Color color)
        {
            string folder = Path.GetDirectoryName(outputPrefabPath)?.Replace(Path.DirectorySeparatorChar, '/');
            string path = folder + "/" + name;
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material != null)
            {
                return material;
            }

            EnsureFolder(folder);
            material = new Material(Shader.Find("Unlit/Color")) { color = color };
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        /// <summary>
        /// 座席の自動の位置。砲塔自身のメッシュの範囲の上面の中央を、親（砲塔）の座標で返す。
        /// 子（砲身）を含めると前へずれるので含めない。砲塔自身にメッシュがなければ、砲身の階層を除いた子から求める。
        /// メッシュがなければ親の原点。
        /// </summary>
        private static Vector3 SeatBasePosition(Transform seatParent, Transform root, Transform barrel)
        {
            Vector3 top = YakimaTankBounds.TryGetOwnBounds(seatParent, root, out Bounds bounds, barrel)
                ? new Vector3(bounds.center.x, bounds.max.y, bounds.center.z)
                : root.InverseTransformPoint(seatParent.position);
            return seatParent.InverseTransformPoint(root.TransformPoint(top));
        }

        /// <summary>
        /// 元のモデルのトリガーでないコライダーを、生成 Prefab の中で無効にする（元のアセットは変えない）。
        /// Walkthrough にそろえる案は採らない。車体の物理に残って質量の分布が変わり、凸でない MeshCollider は動く Rigidbody の下で使えない。
        /// 生成した砲口の下（演出の素材の複製）は元のモデルではないので触れない。素材のコライダーは #16 の Warning で知らせる。
        /// </summary>
        private static void DisableSolidModelColliders(GameObject modelInstance, Transform generatedMuzzle, Action<string, bool> record)
        {
            foreach (Collider collider in modelInstance.GetComponentsInChildren<Collider>(true)
                         .Where(c => !c.isTrigger && (generatedMuzzle == null || !c.transform.IsChildOf(generatedMuzzle))))
            {
                collider.enabled = false;
                record($"{ModelName}/{YakimaTankModelPaths.GetPath(collider.transform, modelInstance.transform)} の {collider.GetType().Name}（無効）", false);
            }
        }

        private static T FindOrAdd<T>(GameObject owner, out bool created) where T : UdonSharpBehaviour
        {
            T found = FindProxy<T>(owner, false);
            created = found == null;
            return created ? UdonSharpUndo.AddComponent<T>(owner) : found;
        }

        private static T FindProxy<T>(GameObject owner, bool includeChildren) where T : UdonSharpBehaviour
        {
            UdonBehaviour[] behaviours = (includeChildren ? owner.GetComponentsInChildren<UdonBehaviour>(true) : owner.GetComponents<UdonBehaviour>())
                .Where(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(T))
                .ToArray();
            if (behaviours.Length > 1)
            {
                throw new InvalidOperationException($"{typeof(T).Name} の Udon が 2 つ以上あります。生成 Prefab を手で変えていないか確かめてください。");
            }

            return behaviours.Length == 0 ? null : (T)UdonSharpEditorUtility.GetProxyBehaviour(behaviours[0]);
        }

        /// <summary>
        /// UdonSharp は同期方式をシーンのオブジェクトでしか直さない。Prefab の側で合わせておかないと、
        /// シーンを開くたびにインスタンスの側で直され、手の変更と同じ上書きが残る。
        /// </summary>
        private static void ApplySyncMethod(UdonSharpBehaviour proxy)
        {
            UdonBehaviour udon = UdonSharpEditorUtility.GetBackingUdonBehaviour(proxy);
            if (TryGetSyncType(proxy.GetType(), out Networking.SyncType sync) && udon.SyncMethod != sync)
            {
                udon.SyncMethod = sync;
            }
        }

        internal static bool TryGetSyncType(Type type, out Networking.SyncType sync)
        {
            var attribute = type == null ? null : (UdonBehaviourSyncModeAttribute)Attribute.GetCustomAttribute(type, typeof(UdonBehaviourSyncModeAttribute));
            switch (attribute == null ? BehaviourSyncMode.Any : attribute.behaviourSyncMode)
            {
                case BehaviourSyncMode.None:
                    sync = Networking.SyncType.None;
                    return true;
                case BehaviourSyncMode.Continuous:
                    sync = Networking.SyncType.Continuous;
                    return true;
                case BehaviourSyncMode.Manual:
                    sync = Networking.SyncType.Manual;
                    return true;
                case BehaviourSyncMode.NoVariableSync:
                    // U# は、同じ GameObject に Manual がなければ NoVariableSync を Continuous にそろえる（変数は送らない）。
                    sync = Networking.SyncType.Continuous;
                    return true;
                default:
                    sync = default;
                    return false;
            }
        }

        private static GameObject FindOrReplaceModel(GameObject root, GameObject model, SetupResult result)
        {
            GameObject found = null;
            // 生成が置いた「Model」だけを見る。利用者が足したほかの入れ子の Prefab は消さない。
            foreach (Transform child in root.transform.Cast<Transform>().Where(t => t.name == ModelName).ToList())
            {
                if (!PrefabUtility.IsAnyPrefabInstanceRoot(child.gameObject))
                {
                    continue;
                }

                if (PrefabUtility.GetCorrespondingObjectFromSource(child.gameObject) == model && found == null)
                {
                    found = child.gameObject;
                    continue;
                }

                result.Removed.Add(child.name + "（前のモデル）");
                Object.DestroyImmediate(child.gameObject);
            }

            return found;
        }

        private static Dictionary<Object, Transform> BuildLookup(GameObject modelInstance, string modelPath)
        {
            var lookup = new Dictionary<Object, Transform>();
            foreach (Transform transform in modelInstance.GetComponentsInChildren<Transform>(true))
            {
                Transform source = PrefabUtility.GetCorrespondingObjectFromSourceAtPath(transform, modelPath);
                if (source != null && !lookup.ContainsKey(source))
                {
                    lookup.Add(source, transform);
                }
            }

            return lookup;
        }

        private static YakimaTankWheelSpec Wheel(Transform wheel, Transform root, YakimaTankSetupSettingsV0_8 settings)
        {
            if (YakimaTankBounds.TryGetLocalBounds(wheel, root, out Bounds bounds))
            {
                float radius = settings.wheelRadius > 0f ? settings.wheelRadius : YakimaTankSetupMath.WheelRadiusFromBounds(bounds);
                if (radius <= 0.001f)
                {
                    throw new InvalidOperationException("転輪の半径が 0 です: " + wheel.name);
                }

                return new YakimaTankWheelSpec { Center = bounds.center, Radius = radius };
            }

            return new YakimaTankWheelSpec { Center = root.InverseTransformPoint(wheel.position), Radius = settings.wheelRadius };
        }

        private static Transform EnsureChild(Transform parent, string name, out bool created)
        {
            foreach (Transform child in parent)
            {
                if (child.name == name && !PrefabUtility.IsPartOfPrefabInstance(child))
                {
                    created = false;
                    return child;
                }
            }

            created = true;
            return CreateChild(parent, name).transform;
        }

        private static GameObject CreateChild(Transform parent, string name)
        {
            var gameObject = new GameObject(name);
            gameObject.transform.SetParent(parent, false);
            return gameObject;
        }

        /// <summary>
        /// ObjectFactory.CreateGameObject は、ほかのシーンを指定しても開いているシーンに未保存の印を付ける。
        /// new GameObject はいったん開いているシーンにできるが、すぐに移せば印は付かない。
        /// </summary>
        internal static GameObject CreateInScene(Scene scene, string name)
        {
            var gameObject = new GameObject(name);
            SceneManager.MoveGameObjectToScene(gameObject, scene);
            return gameObject;
        }

        private static YakimaTankVehicle FindVehicleProxy(GameObject root)
        {
            return FindProxy<YakimaTankVehicle>(root, false);
        }

        // 作り直すとシーンからの参照が切れるので、前の WheelCollider を番号ごとに使い回す。
        private static WheelCollider[] ReconcileWheels(
            WheelCollider[] existing, List<YakimaTankWheelSpec> specs, string prefix, Transform container, Transform root,
            YakimaTankSetupSettingsV0_8 settings, float spring, float damper, bool updating, SetupResult result)
        {
            existing = existing ?? new WheelCollider[0];
            var colliders = new WheelCollider[specs.Count];
            for (int index = 0; index < specs.Count; index++)
            {
                WheelCollider collider = index < existing.Length && existing[index] != null && existing[index].transform.IsChildOf(root)
                    ? existing[index]
                    : null;
                bool created = collider == null;
                if (created)
                {
                    collider = CreateChild(container, prefix + index).AddComponent<WheelCollider>();
                }

                Configure(collider, specs[index], container, settings, spring, damper);
                collider.gameObject.name = prefix + index;
                (created || !updating ? result.Created : result.Updated).Add(WheelsName + "/" + collider.gameObject.name);
                colliders[index] = collider;
            }

            for (int index = specs.Count; index < existing.Length; index++)
            {
                if (existing[index] != null && existing[index].transform.IsChildOf(container))
                {
                    result.Removed.Add(WheelsName + "/" + existing[index].gameObject.name);
                    Object.DestroyImmediate(existing[index].gameObject);
                }
            }

            return colliders;
        }

        private static void Configure(WheelCollider collider, YakimaTankWheelSpec spec, Transform container, YakimaTankSetupSettingsV0_8 settings, float spring, float damper)
        {
            container.localPosition = Vector3.zero;
            container.localRotation = Quaternion.identity;
            container.localScale = Vector3.one;
            Transform transform = collider.transform;
            transform.SetParent(container, false);
            transform.localPosition = YakimaTankSetupMath.WheelColliderPosition(spec.Center, settings.suspensionDistance, WheelTargetPosition);
            transform.localRotation = Quaternion.identity;
            transform.localScale = Vector3.one;
            collider.radius = spec.Radius;
            collider.mass = settings.wheelMass;
            collider.suspensionDistance = settings.suspensionDistance;
            collider.suspensionSpring = new JointSpring { spring = spring, damper = damper, targetPosition = WheelTargetPosition };
            WheelFrictionCurve forward = collider.forwardFriction;
            forward.stiffness = settings.forwardFrictionStiffness;
            collider.forwardFriction = forward;
            WheelFrictionCurve sideways = collider.sidewaysFriction;
            sideways.stiffness = settings.sidewaysFrictionStiffness;
            collider.sidewaysFriction = sideways;
        }

        /// <summary>生成が足す U# の部品と、生成 Prefab の中の数。</summary>
        private static KeyValuePair<Type, int>[] GeneratedBehaviours(YakimaTankSetupSettingsV0_8 settings)
        {
            return new[]
            {
                new KeyValuePair<Type, int>(typeof(YakimaTankVehicle), 1),
                new KeyValuePair<Type, int>(typeof(YakimaTankVehicleSync), 1),
                new KeyValuePair<Type, int>(typeof(YakimaTankControlState), 1),
                new KeyValuePair<Type, int>(typeof(YakimaTankDesktopInput), 1),
                new KeyValuePair<Type, int>(typeof(YakimaTankVRInput), 1),
                new KeyValuePair<Type, int>(typeof(YakimaTankBoarding), 1),
                new KeyValuePair<Type, int>(typeof(YakimaTankSeat), 1),
                new KeyValuePair<Type, int>(typeof(YakimaTankWeaponSync), 1),
                new KeyValuePair<Type, int>(typeof(YakimaTankShell), YakimaTankSetupMath.ShellCount(settings.shellLifetime, settings.reloadTime)),
                new KeyValuePair<Type, int>(typeof(YakimaTankHitbox), 2),
                new KeyValuePair<Type, int>(typeof(YakimaTankLife), 1),
                new KeyValuePair<Type, int>(typeof(YakimaTankVehicleEffects), 1)
            };
        }

        /// <summary>検査の共通工程（2A-5）。保存前に必須参照・個数・同期モード・元モデルとの対応を検査する。</summary>
        private static void Inspect(YakimaTankSetupSettingsV0_8 settings, GameObject root)
        {
            Require(root.GetComponentsInChildren<Rigidbody>(true).Length == 1, "Rigidbody はルートに 1 つだけのはずです。");
            foreach (KeyValuePair<Type, int> generated in GeneratedBehaviours(settings))
            {
                Require(root.GetComponentsInChildren<UdonBehaviour>(true).Count(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == generated.Key) == generated.Value,
                    $"{generated.Key.Name} の Udon は {generated.Value} つのはずです。");
            }

            Require(root.transform.Cast<Transform>().Count(t => t.name == ModelName && PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)) == 1, "元のモデルの入れ子の Prefab は 1 つだけのはずです。");
            YakimaTankVehicle vehicle = FindVehicleProxy(root);
            Require(vehicle.leftWheels.Length == settings.leftWheels.Length && vehicle.rightWheels.Length == settings.rightWheels.Length, "WheelCollider の数が設定と合いません。");
            Require(vehicle.leftWheels.Concat(vehicle.rightWheels).All(w => w != null && w.transform.IsChildOf(root.transform)), "WheelCollider の参照が欠けています。");
            Require(root.GetComponentsInChildren<WheelCollider>(true).Length == settings.leftWheels.Length + settings.rightWheels.Length, "参照されていない WheelCollider があります。");

            Require(root.GetComponentsInChildren<VRCStation>(true).Length == 1, "座席（VRCStation）は 1 つだけのはずです。");
            YakimaTankSeat seat = FindProxy<YakimaTankSeat>(root, true);
            Require(seat.station != null && seat.boarding != null && seat.vehicle == vehicle && seat.control != null && seat.desktopInput != null && seat.vrInput != null,
                "座席の参照が欠けています。");
            Require(vehicle.control != null && vehicle.control == seat.control, "車両の共通操作値の参照が欠けています。");
            Require(seat.transform.parent == root.transform, "座席がルートの下にありません。");
            // 生成した砲塔・砲身が、設定の砲塔のリストの要素 0 から作ったものかを、元のモデルの対応で確かめる（名前だけでは同名の別の階層と区別できない）。
            string modelPath = AssetDatabase.GetAssetPath(settings.modelPrefab);
            Transform SourceOf(Transform generated) => generated == null ? null : PrefabUtility.GetCorrespondingObjectFromSourceAtPath(generated, modelPath);
            YakimaTankTurretEntry mapped = settings.FirstTurret;
            Transform turret = mapped?.turret == null || seat.seatAnchor == null ? null : seat.seatAnchor.parent;
            Require(turret != null && SourceOf(turret) == mapped.turret && seat.seatAnchor.name == SeatAnchorName, "座席の位置の参照が、砲塔（砲塔のリストの要素 0）の下にありません。");
            YakimaTankVehicleSync sync = FindProxy<YakimaTankVehicleSync>(root, false);
            Require(sync != null && sync.vehicle == vehicle && sync.seat == seat && sync.body == root.GetComponent<Rigidbody>() && vehicle.sync == sync && seat.sync == sync,
                "同期の Udon の参照が欠けています。");
            Collider box = root.transform.Find(CollidersName + "/" + BodyColliderName)?.GetComponent<BoxCollider>();
            Require(sync.physicsColliders != null && sync.physicsColliders.Length == 1 + vehicle.leftWheels.Length + vehicle.rightWheels.Length &&
                    sync.physicsColliders.Contains(box) && vehicle.leftWheels.Concat(vehicle.rightWheels).All(w => sync.physicsColliders.Contains(w)),
                "同期の Udon が、車体のコライダーと WheelCollider をそろえて持っていません。");
            Require(box != null && sync.bodyCollider == box, "同期の Udon の、接触に使う車体のコライダーの参照が欠けています。");
            Require(seat.boarding.seat == seat && seat.boarding.area != null && seat.boarding.area.isTrigger && seat.boarding.area.gameObject.layer == DefaultLayer,
                "乗車の判定が、座席を指す Default のトリガーではありません。");

            YakimaTankWeaponSync weapon = FindProxy<YakimaTankWeaponSync>(root, true);
            Require(weapon.transform.parent == root.transform && weapon.name == WeaponName, "武器の同期の Udon が、ルートの子の Weapon にありません。");
            Require(weapon.vehicleSync == sync && weapon.seat == seat && weapon.control == seat.control && weapon.turret == turret && seat.weapon == weapon &&
                    weapon.barrel != null && weapon.barrel.IsChildOf(turret) && SourceOf(weapon.barrel) == mapped.barrel &&
                    weapon.muzzle != null && weapon.muzzle.parent == weapon.barrel,
                "武器の同期の Udon の参照が欠けているか、砲身が砲塔のリストの要素 0 の砲身ではありません。");
            Require(weapon.shells != null && weapon.shells.Length == YakimaTankSetupMath.ShellCount(settings.shellLifetime, settings.reloadTime) && weapon.shells.All(shell => shell != null && shell.weapon == weapon && shell.shellRenderer != null),
                "武器の同期の Udon が、砲弾をそろえて持っていません。");
            YakimaTankHitbox[] hitboxes = root.GetComponentsInChildren<UdonBehaviour>(true)
                .Where(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankHitbox))
                .Select(b => (YakimaTankHitbox)UdonSharpEditorUtility.GetProxyBehaviour(b))
                .ToArray();
            Require(hitboxes.All(hitbox => hitbox.vehicle == sync && hitbox.GetComponent<BoxCollider>() is BoxCollider area && area.isTrigger && area.enabled &&
                                           hitbox.gameObject.layer == DefaultLayer) &&
                    hitboxes.Any(hitbox => hitbox.transform.parent == root.transform && hitbox.name == HitboxName) &&
                    hitboxes.Any(hitbox => (hitbox.transform.parent == turret || hitbox.transform.parent == root.transform) && hitbox.name == TurretHitboxName),
                "命中用のトリガーが、車体と砲塔の Default のトリガーで車体の同期の Udon を指していません。");

            YakimaTankLife life = FindProxy<YakimaTankLife>(root, false);
            Require(life != null && life.vehicle == vehicle && life.vehicleSync == sync && life.seat == seat && life.weapon == weapon &&
                    vehicle.life == life && seat.life == life && weapon.life == life && sync.weapon == weapon && hitboxes.All(hitbox => hitbox.life == life),
                "生存の状態の Udon がルートにないか、参照が欠けています。");
            Require(life.healthBar != null && life.healthBar.parent == root.transform && life.healthBar.name == HealthBarName &&
                    life.healthFill != null && life.healthFill.parent == life.healthBar &&
                    life.healthBar.GetComponentsInChildren<Collider>(true).Length == 0,
                "HP のバーがルートの下にないか、コライダーが付いています。");

            int walkthrough = YakimaTankSetupValidator.FindLayer(YakimaTankSetupValidator.WalkthroughLayer);
            Transform bodyCollider = root.transform.Find(CollidersName + "/" + BodyColliderName);
            Require(bodyCollider != null && bodyCollider.gameObject.layer == walkthrough && vehicle.leftWheels.Concat(vehicle.rightWheels).All(w => w.gameObject.layer == walkthrough),
                $"車体のコライダーと WheelCollider が {YakimaTankSetupValidator.WalkthroughLayer} にありません。");
            Transform model = root.transform.Find(ModelName);
            Require(model.GetComponentsInChildren<Collider>(true).Where(c => !c.transform.IsChildOf(weapon.muzzle)).All(c => c.isTrigger || !c.enabled),
                "元のモデルのトリガーでないコライダーが有効のままです。");

            YakimaTankVehicleEffects effects = FindProxy<YakimaTankVehicleEffects>(root, true);
            Require(effects.transform.parent == root.transform && effects.name == EffectsName && effects.GetComponents<UdonBehaviour>().Length == 1,
                "走行の演出の Udon が、ルートの子の Effects に 1 つだけではありません。");
            Require(effects.root == root.transform && effects.vehicleSync == sync && effects.life == life, "走行の演出の Udon の、ルート・車体の同期・生存の状態の参照が欠けています。");
            Require(Mathf.Abs(sync.halfTrackWidth - effects.halfTrackWidth) <= 1e-4f &&
                    Mathf.Approximately(sync.engineFullLoadSpeed, settings.engineFullLoadSpeed),
                "同期の Udon に、表示用回転数の計算に使う左右の履帯の中心の間隔の半分と全負荷の速さが入っていません。");
            AudioSource engine = effects.engineSource;

            // 演出の素材の複製の中の音源（着弾音など）は素材の物なので数えない。
            Require(effects.GetComponentsInChildren<AudioSource>(true).Count(source => !PrefabUtility.IsPartOfPrefabInstance(source)) == 1 &&
                    engine != null && engine.transform.parent == effects.transform && engine.name == EngineSoundName &&
                    engine.clip == settings.engineLoopClip && engine.loop && !engine.playOnAwake && Mathf.Approximately(engine.spatialBlend, 1f),
                "エンジン音の音源が、Effects の子の EngineSound に、設定のクリップでループ・自動で鳴らさない・3D の 1 本ではありません。");

            // 表示の輪は、設定の輪と同じ順に、生成したモデルの中の同じ輪を指す。WheelCollider の Transform は回さない。
            bool SameWheels(Transform[] shown, float[] radii, Transform[] mapped, bool required) =>
                shown != null && radii != null && mapped != null && shown.Length == mapped.Length && radii.Length == shown.Length &&
                shown.Select((wheel, index) => mapped[index] == null && !required
                    ? wheel == null
                    : wheel != null && wheel.IsChildOf(model) && SourceOf(wheel) == mapped[index] && wheel.GetComponent<WheelCollider>() == null).All(same => same);
            Require(SameWheels(effects.leftRoadWheels, effects.leftRoadWheelRadii, settings.leftWheels, true) &&
                    SameWheels(effects.rightRoadWheels, effects.rightRoadWheelRadii, settings.rightWheels, true) &&
                    effects.leftRoadWheelRadii.Concat(effects.rightRoadWheelRadii).All(radius => radius > 0f),
                "走行の演出の転輪が、設定の転輪と同じ順の生成したモデルの中の輪と半径ではありません。");
            Require(SameWheels(effects.leftExtraWheels, effects.leftExtraWheelRadii, settings.leftExtraWheels ?? new Transform[0], false) &&
                    SameWheels(effects.rightExtraWheels, effects.rightExtraWheelRadii, settings.rightExtraWheels ?? new Transform[0], false),
                "走行の演出の回すだけの輪が、設定の回すだけの輪と同じ順の生成したモデルの中の輪ではありません。");
            // 表示輪の上下の結線（#41 段階1）。物理輪は車両の輪と同じ順、基準中心は表示転輪から求め直した中心と合う。
            bool SamePhysics(WheelCollider[] physics, WheelCollider[] vehicleWheels, Vector3[] centers, Transform[] shown) =>
                physics != null && centers != null && physics.Length == shown.Length && centers.Length == shown.Length &&
                physics.SequenceEqual(vehicleWheels) &&
                centers.Select((center, index) => Vector3.Distance(center, Wheel(shown[index], root.transform, settings).Center) <= 1e-4f).All(same => same);
            Require(SamePhysics(effects.leftPhysicsWheels, vehicle.leftWheels, effects.leftRoadWheelCenters, effects.leftRoadWheels) &&
                    SamePhysics(effects.rightPhysicsWheels, vehicle.rightWheels, effects.rightRoadWheelCenters, effects.rightRoadWheels) &&
                    Mathf.Approximately(effects.suspensionDistance, settings.suspensionDistance) &&
                    Mathf.Approximately(effects.suspensionTargetPosition, WheelTargetPosition) &&
                    effects.groundMask == ShellMask(),
                "走行の演出の表示輪の結線（物理輪・基準中心・サスペンション・地面照会のマスク）が、生成した車両と合いません。");

            Animator display = root.GetComponent<Animator>();
            var controller = display == null ? null : display.runtimeAnimatorController as AnimatorController;
            Require(root.GetComponents<Animator>().Length == 1 && effects.trackAnimator == display && !display.applyRootMotion && controller != null &&
                    AssetDatabase.GetAssetPath(controller) == YakimaTankTrackDisplay.ControllerPath(settings.outputPrefabPath) &&
                    YakimaTankTrackDisplay.HasTrackLayers(controller),
                "履帯の表示用 Animator が、ルートに 1 つで、出力 Prefab の左右 2 レイヤーの Controller を持ち、走行の演出の Udon から指されている形ではありません。");
            Require(model.GetComponentsInChildren<Animator>(true).All(animator => animator.runtimeAnimatorController != controller),
                "元のモデルの Animator が、履帯の表示用の Controller を指しています。");
            Require(TrackSideWired(controller, YakimaTankTrackDisplay.LeftLayer, effects.leftTrackLayer, effects.leftTrackState, settings.leftTrackClip) &&
                    TrackSideWired(controller, YakimaTankTrackDisplay.RightLayer, effects.rightTrackLayer, effects.rightTrackState, settings.rightTrackClip) &&
                    display.enabled == (effects.leftTrackLayer >= 0 || effects.rightTrackLayer >= 0),
                "走行の演出の Udon に渡した履帯のレイヤーと状態が、表示用の Controller の左右の状態と合いません。");

            InspectCombatEffects(settings, weapon, life, effects);
        }

        /// <summary>
        /// 戦闘の演出（#15 SPEC 1.5）。素材のある物だけが生成した車両の中の決まった所に 1 つ（着弾は砲弾と同じ数）、無効で、その素材の入れ子の Prefab として置かれ、
        /// 演出の Udon から指される。武器と生存の状態は演出の Udon を指す。
        /// </summary>
        private static void InspectCombatEffects(YakimaTankSetupSettingsV0_8 settings, YakimaTankWeaponSync weapon, YakimaTankLife life, YakimaTankVehicleEffects effects)
        {
            Require(weapon.effects == effects && life.effects == effects, "武器の同期の Udon か生存の状態の Udon が、走行の演出の Udon を指していません。");

            bool Cloned(GameObject clone, GameObject material, Transform parent, string name) =>
                (parent == null || parent.Cast<Transform>().Count(t => t.name == name) == (material == null ? 0 : 1)) &&
                (material == null
                    ? clone == null
                    : clone != null && clone.transform.parent == parent && clone.name == name && !clone.activeSelf &&
                      PrefabUtility.IsAnyPrefabInstanceRoot(clone) && PrefabUtility.GetCorrespondingObjectFromSource(clone) == material);

            Transform fire = effects.fireEffects;
            Require(settings.muzzleFlashPrefab != null || settings.fireClip != null
                    ? fire != null && fire.parent == weapon.muzzle && fire.name == FireEffectsName && weapon.muzzle.Cast<Transform>().Count(t => t.name == FireEffectsName) == 1
                    : fire == null && weapon.muzzle.Find(FireEffectsName) == null,
                "発砲の演出の置き場所が、閃光か発射音の素材があるときだけ砲口の子の FireEffects に 1 つある形ではありません。");
            Require(Cloned(effects.muzzleFlash, settings.muzzleFlashPrefab, fire, FlashName),
                "閃光の複製が、素材があるときだけ FireEffects の子に無効で 1 つある形ではありません。");
            AudioSource source = effects.fireSource;
            Require(settings.fireClip == null
                    ? source == null
                    : source != null && source.transform.parent == fire && source.name == FireSoundName && source.clip == settings.fireClip &&
                      !source.loop && !source.playOnAwake && Mathf.Approximately(source.spatialBlend, 1f),
                "発射音の音源が、素材があるときだけ FireEffects の子の FireSound に、設定のクリップでループせず自動で鳴らさない 3D の 1 本ではありません。");
            Require(fire == null || fire.GetComponentsInChildren<AudioSource>(true).Count(s => !PrefabUtility.IsPartOfPrefabInstance(s)) == (source == null ? 0 : 1),
                "FireEffects に、発射音のほかの音源があります。");

            Transform impacts = effects.impactContainer;
            GameObject[] slots = effects.impactSlots ?? new GameObject[0];
            Require(settings.impactEffectPrefab == null
                    ? impacts == null && slots.Length == 0 && effects.transform.Find(ImpactsName) == null
                    : impacts != null && impacts.parent == effects.transform && impacts.name == ImpactsName &&
                      slots.Length == weapon.shells.Length && impacts.childCount == slots.Length &&
                      slots.Select((slot, index) => Cloned(slot, settings.impactEffectPrefab, impacts, ImpactName + index)).All(cloned => cloned),
                "着弾の複製が、素材があるときだけ Effects の子の Impacts に、砲弾と同じ数だけ無効である形ではありません。");
            Require(Cloned(effects.destroyedEffect, settings.destroyedEffectPrefab, effects.transform, DestroyedEffectName) &&
                    Cloned(effects.destroyedBurst, settings.destroyedBurstPrefab, effects.transform, DestroyedBurstName),
                "破壊中と破壊の瞬間の複製が、素材があるときだけ Effects の子に無効で 1 つずつある形ではありません。");
        }

        /// <summary>
        /// その側の状態の結線と、演出の Udon に渡した値が合うか。使う側は、決まったレイヤーの状態のハッシュと設定のクリップを持つ。
        /// 使わない側（レイヤーが -1）は、状態がクリップを持たない。
        /// </summary>
        private static bool TrackSideWired(AnimatorController controller, int index, int layer, int state, AnimationClip clip)
        {
            Motion motion = YakimaTankTrackDisplay.State(controller, index).motion;
            return layer == YakimaTankTrackDisplay.UnusedLayer
                ? motion == null
                : layer == index && state == YakimaTankTrackDisplay.StateHash(controller, index) && clip != null && motion == clip;
        }

        // 検査の共通工程（2A-5）の保存後分。UdonSharp の値は裏の UdonBehaviour に写して初めて Prefab に残るので、保存した Prefab を読み直して確かめる。
        private static void InspectSaved(YakimaTankSetupSettingsV0_8 settings, string path, SavedWheelExpectation[] expectedWheels)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Require(prefab != null, "保存した Prefab を読めません: " + path);
            foreach (Type type in GeneratedBehaviours(settings).Select(generated => generated.Key))
            {
                UdonBehaviour saved = SavedUdon(prefab, type);
                Require(saved != null && saved.programSource != null, $"保存した Prefab に {type.Name} の Udon がありません。");
                Require(!TryGetSyncType(type, out Networking.SyncType expected) || saved.SyncMethod == expected,
                    $"保存した Prefab の {type.Name} の Udon の同期方式が、スクリプトの指定と違います。");
            }

            UdonBehaviour seat = SavedUdon(prefab, typeof(YakimaTankSeat));
            foreach (string name in new[]
                     {
                         nameof(YakimaTankSeat.station), nameof(YakimaTankSeat.boarding), nameof(YakimaTankSeat.vehicle),
                         nameof(YakimaTankSeat.control), nameof(YakimaTankSeat.desktopInput), nameof(YakimaTankSeat.vrInput)
                     })
            {
                Require(HasReference(seat, name), $"保存した Prefab の座席の Udon に {name} の参照が入っていません。");
            }

            Require(HasReference(seat, nameof(YakimaTankSeat.sync)), "保存した Prefab の座席の Udon に同期の Udon の参照が入っていません。");
            Require(HasReference(seat, nameof(YakimaTankSeat.weapon)) && HasReference(seat, nameof(YakimaTankSeat.seatAnchor)),
                "保存した Prefab の座席の Udon に武器の同期の Udon か位置の参照が入っていません。");
            UdonBehaviour savedWeapon = SavedUdon(prefab, typeof(YakimaTankWeaponSync));
            foreach (string name in new[]
                     {
                         nameof(YakimaTankWeaponSync.vehicleSync), nameof(YakimaTankWeaponSync.seat), nameof(YakimaTankWeaponSync.control),
                         nameof(YakimaTankWeaponSync.turret), nameof(YakimaTankWeaponSync.barrel), nameof(YakimaTankWeaponSync.muzzle)
                     })
            {
                Require(HasReference(savedWeapon, name), $"保存した Prefab の武器の同期の Udon に {name} の参照が入っていません。");
            }

            Require(savedWeapon.publicVariables.TryGetVariableValue(nameof(YakimaTankWeaponSync.shells), out object savedShells) &&
                    savedShells is Array shellArray && shellArray.Length == YakimaTankSetupMath.ShellCount(settings.shellLifetime, settings.reloadTime) && shellArray.Cast<object>().All(shell => shell is Object reference && reference != null),
                "保存した Prefab の武器の同期の Udon に砲弾の参照が入っていません。");
            Require(savedWeapon.publicVariables.TryGetVariableValue(nameof(YakimaTankWeaponSync.reloadTime), out float reload) && Mathf.Approximately(reload, settings.reloadTime),
                "保存した Prefab の武器の同期の Udon に装填の時間が入っていません。");
            Require(HasReference(savedWeapon, nameof(YakimaTankWeaponSync.life)) &&
                    savedWeapon.publicVariables.TryGetVariableValue(nameof(YakimaTankWeaponSync.damage), out float damage) && Mathf.Approximately(damage, settings.damage),
                "保存した Prefab の武器の同期の Udon に生存の状態の参照かダメージが入っていません。");
            UdonBehaviour savedLife = SavedUdon(prefab, typeof(YakimaTankLife));
            foreach (string name in new[]
                     {
                         nameof(YakimaTankLife.vehicle), nameof(YakimaTankLife.vehicleSync), nameof(YakimaTankLife.seat), nameof(YakimaTankLife.weapon),
                         nameof(YakimaTankLife.healthBar), nameof(YakimaTankLife.healthFill)
                     })
            {
                Require(HasReference(savedLife, name), $"保存した Prefab の生存の状態の Udon に {name} の参照が入っていません。");
            }

            Require(savedLife.publicVariables.TryGetVariableValue(nameof(YakimaTankLife.maxHealth), out float maxHealth) && Mathf.Approximately(maxHealth, settings.maxHealth) &&
                    savedLife.publicVariables.TryGetVariableValue(nameof(YakimaTankLife.respawnDelay), out float respawnDelay) && Mathf.Approximately(respawnDelay, settings.respawnDelay),
                "保存した Prefab の生存の状態の Udon に HP・復活の値が入っていません。");
            Require(HasReference(seat, nameof(YakimaTankSeat.life)), "保存した Prefab の座席の Udon に生存の状態の参照が入っていません。");
            Require(prefab.GetComponentsInChildren<UdonBehaviour>(true)
                    .Where(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankHitbox))
                    .All(b => HasReference(b, nameof(YakimaTankHitbox.life))),
                "保存した Prefab の命中用のトリガーの Udon に生存の状態の参照が入っていません。");
            UdonBehaviour savedSync = SavedUdon(prefab, typeof(YakimaTankVehicleSync));
            foreach (string name in new[]
                     {
                         nameof(YakimaTankVehicleSync.vehicle), nameof(YakimaTankVehicleSync.seat), nameof(YakimaTankVehicleSync.body),
                         nameof(YakimaTankVehicleSync.bodyCollider), nameof(YakimaTankVehicleSync.weapon)
                     })
            {
                Require(HasReference(savedSync, name), $"保存した Prefab の同期の Udon に {name} の参照が入っていません。");
            }

            Require(savedSync.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleSync.physicsColliders), out Collider[] shapes) &&
                    shapes != null && shapes.Length == 1 + settings.leftWheels.Length + settings.rightWheels.Length && shapes.All(c => c != null),
                "保存した Prefab の同期の Udon に物理の形の参照が入っていません。");
            Require(savedSync.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleSync.sendInterval), out float interval) && Mathf.Approximately(interval, settings.sendInterval),
                "保存した Prefab の同期の Udon に送る間隔が入っていません。");
            Require(savedSync.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleSync.contactMaxPushAcceleration), out float maxPush) &&
                    Mathf.Approximately(maxPush, settings.contactMaxPushAcceleration),
                "保存した Prefab の同期の Udon に接触の値が入っていません。");
            // 書かれていない値だけを宣言の初期値とみなす（SavedValue）。
            // 旧形式で生成した Prefab との判別は、生成成功時に付ける形式3の記録（アセットラベル）で行う。
            // 既存 Prefab のその場更新で旧形式・前回の同期値が残っていないことを、3領域とも確かめる。
            Require(SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncFormat), YakimaTankVehicleSync.SyncFormat) == YakimaTankVehicleSync.SyncFormat &&
                    SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncEpoch), 0) == 0 &&
                    SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncPosition), Vector3.zero) == Vector3.zero &&
                    SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncRotation), Quaternion.identity) == Quaternion.identity &&
                    SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncVelocity), Vector3.zero) == Vector3.zero &&
                    SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncAngularVelocity), Vector3.zero) == Vector3.zero &&
                    !SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncStopped), false) &&
                    SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncDriver), YakimaTankVehicleSync.NoPlayer) == YakimaTankVehicleSync.NoPlayer &&
                    SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncSender), YakimaTankVehicleSync.NoPlayer) == YakimaTankVehicleSync.NoPlayer &&
                    SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncResetApplied), YakimaTankResetController.Unknown) == YakimaTankResetController.Unknown &&
                    SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncThrottle), 0f) == 0f &&
                    SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncSteer), 0f) == 0f &&
                    SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncBrake), 0f) == 0f &&
                    SavedValue(savedSync, nameof(YakimaTankVehicleSync.syncEngineRpm), 0f) == 0f,
                "保存した Prefab の同期の Udon が同期形式3の初期値になっていません。");
            Require(SavedValue(savedWeapon, nameof(YakimaTankWeaponSync.syncFormat), YakimaTankWeaponSync.SyncFormat) == YakimaTankWeaponSync.SyncFormat &&
                    SavedValue(savedWeapon, nameof(YakimaTankWeaponSync.syncYaw), 0f) == 0f &&
                    SavedValue(savedWeapon, nameof(YakimaTankWeaponSync.syncPitch), 0f) == 0f &&
                    SavedValue(savedWeapon, nameof(YakimaTankWeaponSync.syncLoaded), true) &&
                    SavedValue(savedWeapon, nameof(YakimaTankWeaponSync.syncFireNumber), 0) == 0 &&
                    SavedValue(savedWeapon, nameof(YakimaTankWeaponSync.syncFirePosition), Vector3.zero) == Vector3.zero &&
                    SavedValue(savedWeapon, nameof(YakimaTankWeaponSync.syncFireDirection), Vector3.zero) == Vector3.zero &&
                    SavedValue(savedWeapon, nameof(YakimaTankWeaponSync.syncResetApplied), YakimaTankResetController.Unknown) == YakimaTankResetController.Unknown,
                "保存した Prefab の武器の同期の Udon が同期の初期値になっていません。");
            int[] savedHitPlayers = SavedValue(savedLife, nameof(YakimaTankLife.syncHitPlayers), new int[0]);
            int[] savedHitNumbers = SavedValue(savedLife, nameof(YakimaTankLife.syncHitNumbers), new int[0]);
            Require(SavedValue(savedLife, nameof(YakimaTankLife.syncFormat), YakimaTankLife.SyncFormat) == YakimaTankLife.SyncFormat &&
                    SavedValue(savedLife, nameof(YakimaTankLife.syncHealth), -1) == -1 &&
                    SavedValue(savedLife, nameof(YakimaTankLife.syncRespawnGeneration), 0) == 0 &&
                    savedHitPlayers != null && savedHitPlayers.Length == 0 &&
                    savedHitNumbers != null && savedHitNumbers.Length == 0 &&
                    SavedValue(savedLife, nameof(YakimaTankLife.syncResetApplied), YakimaTankResetController.Unknown) == YakimaTankResetController.Unknown,
                "保存した Prefab の生存の状態の Udon が同期の初期値になっていません。");
            // 既定値と同じ値は書かれないことがある（engineFullLoadSpeed の既定は 4、halfTrackWidth の既定は 0）。
            float savedFullLoadSpeed = SavedValue(savedSync, nameof(YakimaTankVehicleSync.engineFullLoadSpeed), 4f);
            float savedHalfTrackWidth = SavedValue(savedSync, nameof(YakimaTankVehicleSync.halfTrackWidth), 0f);
            Require(Mathf.Approximately(savedFullLoadSpeed, settings.engineFullLoadSpeed) &&
                    savedHalfTrackWidth >= 0f && savedHalfTrackWidth <= float.MaxValue,
                "保存した Prefab の同期の Udon に、表示用回転数の計算に使う値が入っていません。");

            UdonBehaviour boarding = SavedUdon(prefab, typeof(YakimaTankBoarding));
            Require(HasReference(boarding, nameof(YakimaTankBoarding.seat)) && HasReference(boarding, nameof(YakimaTankBoarding.area)),
                "保存した Prefab の乗車の判定の Udon に参照が入っていません。");

            UdonBehaviour udon = SavedUdon(prefab, typeof(YakimaTankVehicle));
            Require(HasReference(udon, nameof(YakimaTankVehicle.control)) && HasReference(udon, nameof(YakimaTankVehicle.sync)) && HasReference(udon, nameof(YakimaTankVehicle.life)),
                "保存した Prefab の車両の Udon に共通操作値か同期の Udon か生存の状態の参照が入っていません。");
            Require(udon.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicle.mass), out float mass) && Mathf.Approximately(mass, settings.mass),
                "保存した Prefab の Udon に質量が入っていません。");
            Require(udon.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicle.leftWheels), out WheelCollider[] left) &&
                    left != null && left.Length == settings.leftWheels.Length && left.All(w => w != null),
                "保存した Prefab の Udon に左の転輪の参照が入っていません。");
            Require(udon.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicle.rightWheels), out WheelCollider[] right) &&
                    right != null && right.Length == settings.rightWheels.Length && right.All(w => w != null),
                "保存した Prefab の Udon に右の転輪の参照が入っていません。");

            InspectSavedEffects(settings, prefab, savedHalfTrackWidth, expectedWheels);
            InspectSavedCombatEffects(settings, prefab);
        }

        /// <summary>
        /// 保存した Prefab の戦闘の演出（#15 SPEC 1.5）。演出の Udon が、保存した Prefab の中の複製と音源を素材のある物だけ指し、複製は無効のまま保存されている。
        /// 武器と生存の状態の Udon は演出の Udon を指す。素材を外した物の参照が裏の Udon に残っていれば、ここで分かる。
        /// </summary>
        private static void InspectSavedCombatEffects(YakimaTankSetupSettingsV0_8 settings, GameObject prefab)
        {
            UdonBehaviour effects = SavedUdon(prefab, typeof(YakimaTankVehicleEffects));
            Require(SavedUdon(prefab, typeof(YakimaTankWeaponSync)).publicVariables.TryGetVariableValue(nameof(YakimaTankWeaponSync.effects), out object fromWeapon) &&
                    fromWeapon is UdonBehaviour weaponTarget && weaponTarget == effects &&
                    SavedUdon(prefab, typeof(YakimaTankLife)).publicVariables.TryGetVariableValue(nameof(YakimaTankLife.effects), out object fromLife) &&
                    fromLife is UdonBehaviour lifeTarget && lifeTarget == effects,
                "保存した Prefab の武器の同期の Udon か生存の状態の Udon が、走行の演出の Udon を指していません。");

            Transform TransformOf(object value) =>
                value is GameObject gameObject && gameObject != null ? gameObject.transform : value is Component component && component != null ? component.transform : null;

            // 素材があれば保存した Prefab の中の物（複製なら無効）を指し、なければ何も指さない。
            bool Wired(object value, bool expected, bool clone)
            {
                Transform target = TransformOf(value);
                return expected ? target != null && target.IsChildOf(prefab.transform) && !(clone && target.gameObject.activeSelf) : target == null;
            }

            object Saved(string name) => effects.publicVariables.TryGetVariableValue(name, out object value) ? value : null;
            bool flash = settings.muzzleFlashPrefab != null;
            bool sound = settings.fireClip != null;
            Require(Wired(Saved(nameof(YakimaTankVehicleEffects.fireEffects)), flash || sound, false) &&
                    Wired(Saved(nameof(YakimaTankVehicleEffects.muzzleFlash)), flash, true) &&
                    Wired(Saved(nameof(YakimaTankVehicleEffects.fireSource)), sound, false) &&
                    (!sound || ((AudioSource)Saved(nameof(YakimaTankVehicleEffects.fireSource))).clip == settings.fireClip),
                "保存した Prefab の走行の演出の Udon が、保存した Prefab の中の発砲の演出を、素材のある物だけ指していません。");

            bool impact = settings.impactEffectPrefab != null;
            GameObject[] slots = effects.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleEffects.impactSlots), out GameObject[] savedSlots) && savedSlots != null
                ? savedSlots
                : new GameObject[0];
            Require(Wired(Saved(nameof(YakimaTankVehicleEffects.impactContainer)), impact, false) &&
                    slots.Length == (impact ? YakimaTankSetupMath.ShellCount(settings.shellLifetime, settings.reloadTime) : 0) &&
                    slots.All(slot => Wired(slot, true, true)) && slots.Distinct().Count() == slots.Length,
                "保存した Prefab の走行の演出の Udon が、保存した Prefab の中の着弾の複製を、素材があるときだけ砲弾と同じ数だけ指していません。");
            Require(Wired(Saved(nameof(YakimaTankVehicleEffects.destroyedEffect)), settings.destroyedEffectPrefab != null, true) &&
                    Wired(Saved(nameof(YakimaTankVehicleEffects.destroyedBurst)), settings.destroyedBurstPrefab != null, true),
                "保存した Prefab の走行の演出の Udon が、保存した Prefab の中の破壊中と破壊の瞬間の複製を、素材のある物だけ指していません。");

            // 生成が置く音源は、エンジン音と、発射音の素材があるときの発射音だけ。複製の中の音源は素材の物なので数えない。
            Transform fire = TransformOf(Saved(nameof(YakimaTankVehicleEffects.fireEffects)));
            Require(effects.GetComponentsInChildren<AudioSource>(true).Count(s => !PrefabUtility.IsPartOfPrefabInstance(s)) == 1 &&
                    (fire == null ? 0 : fire.GetComponentsInChildren<AudioSource>(true).Count(s => !PrefabUtility.IsPartOfPrefabInstance(s))) == (sound ? 1 : 0),
                "保存した Prefab に、エンジン音と発射音のほかに生成した音源があるか、発射音の音源が素材と合いません。");
        }

        /// <summary>保存した Prefab の走行の演出の Udon が、保存した Prefab の中のルート・同期・生存の状態・輪を指し、b と半径を持つ。</summary>
        private static void InspectSavedEffects(YakimaTankSetupSettingsV0_8 settings, GameObject prefab, float savedHalfTrackWidth, SavedWheelExpectation[] expectedWheels)
        {
            UdonBehaviour effects = SavedUdon(prefab, typeof(YakimaTankVehicleEffects));
            bool Inside(object value) => value is Component component && component != null && component.transform.IsChildOf(prefab.transform);
            foreach (string name in new[]
                     {
                         nameof(YakimaTankVehicleEffects.root), nameof(YakimaTankVehicleEffects.vehicleSync), nameof(YakimaTankVehicleEffects.life),
                         nameof(YakimaTankVehicleEffects.engineSource)
                     })
            {
                Require(effects.publicVariables.TryGetVariableValue(name, out object value) && Inside(value),
                    $"保存した Prefab の走行の演出の Udon に、保存した Prefab の中の {name} の参照が入っていません。");
            }

            // UdonSharp は、プログラムの既定値（空の配列）と同じ値を裏の Udon に書かない。書かれていなければ空の配列とみなす。
            T[] Saved<T>(UdonBehaviour udon, string name) => SavedValue(udon, name, Array.Empty<T>());
            bool SamePlace(Component saved, string expected) =>
                expected == null ? saved == null : Inside(saved) && SiblingPath(saved.transform, prefab.transform) == expected;
            bool Near(float saved, float expected) => Mathf.Abs(saved - expected) <= 1e-4f;

            // 表示輪と上下の結線（#41 段階1）は、保存前の検査が通った値と添字ごとに比べる。数と範囲だけでは、左右や順番の入れ替え・中心の違いを見逃す。
            UdonBehaviour savedVehicle = SavedUdon(prefab, typeof(YakimaTankVehicle));
            foreach (SavedWheelExpectation side in expectedWheels)
            {
                Transform[] wheels = Saved<Transform>(effects, side.WheelsName);
                float[] radii = Saved<float>(effects, side.RadiiName);
                Require(wheels.Length == side.Wheels.Length && radii.Length == side.Radii.Length &&
                        side.Wheels.Select((expected, index) => SamePlace(wheels[index], expected) && Near(radii[index], side.Radii[index])).All(same => same),
                    $"保存した Prefab の走行の演出の Udon の {side.WheelsName} と {side.RadiiName} が、保存前の輪と半径に添字ごとに合いません（左右や順番の入れ替え・値の違い）。");
                if (side.PhysicsName == null)
                {
                    continue;
                }

                WheelCollider[] physics = Saved<WheelCollider>(effects, side.PhysicsName);
                WheelCollider[] vehicleWheels = Saved<WheelCollider>(savedVehicle, side.VehicleWheelsName);
                Vector3[] centers = Saved<Vector3>(effects, side.CentersName);
                Require(physics.Length == side.Physics.Length && vehicleWheels.Length == side.Physics.Length && centers.Length == side.Centers.Length &&
                        side.Physics.Select((expected, index) => SamePlace(physics[index], expected) && SamePlace(vehicleWheels[index], expected)).All(same => same) &&
                        side.Centers.Select((expected, index) => Vector3.Distance(centers[index], expected) <= 1e-4f).All(same => same),
                    $"保存した Prefab の走行の演出の Udon の {side.PhysicsName} と {side.CentersName} が、保存前の物理輪（車両の {side.VehicleWheelsName}）と基準中心に添字ごとに合いません。");
            }

            Transform[] leftWheels = Saved<Transform>(effects, nameof(YakimaTankVehicleEffects.leftRoadWheels));
            Transform[] rightWheels = Saved<Transform>(effects, nameof(YakimaTankVehicleEffects.rightRoadWheels));
            Require(effects.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleEffects.suspensionDistance), out float savedSuspension) &&
                    Mathf.Approximately(savedSuspension, settings.suspensionDistance) &&
                    effects.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleEffects.groundMask), out int savedGroundMask) &&
                    savedGroundMask == ShellMask(),
                "保存した Prefab の走行の演出の Udon に、表示輪の結線（サスペンション・地面照会のマスク）が入っていません。");

            // b は保存した Prefab の転輪から求め直して比べる。保存の前の値が裏の Udon に写っていなければ、ここで分かる。
            float expectedHalf = HalfTrackWidth(leftWheels.Select(w => Wheel(w, prefab.transform, settings)), rightWheels.Select(w => Wheel(w, prefab.transform, settings)));
            Require(effects.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleEffects.halfTrackWidth), out float halfTrackWidth) &&
                    Mathf.Abs(halfTrackWidth - expectedHalf) <= 1e-4f &&
                    Mathf.Abs(savedHalfTrackWidth - expectedHalf) <= 1e-4f,
                "保存した Prefab の走行の演出と同期の Udon に、左右の履帯の中心の間隔の半分が入っていません。");

            // 保存した Prefab のルートの Animator と、保存した Controller を読み直して比べる。値が裏の Udon に写っていなければ、ここで分かる。
            Animator display = prefab.GetComponent<Animator>();
            var controller = display == null ? null : display.runtimeAnimatorController as AnimatorController;
            Require(effects.publicVariables.TryGetVariableValue(nameof(YakimaTankVehicleEffects.trackAnimator), out object savedAnimator) &&
                    Inside(savedAnimator) && (Object)savedAnimator == display && controller != null &&
                    AssetDatabase.GetAssetPath(controller) == YakimaTankTrackDisplay.ControllerPath(settings.outputPrefabPath) &&
                    YakimaTankTrackDisplay.HasTrackLayers(controller),
                "保存した Prefab の走行の演出の Udon が、保存した Prefab のルートの履帯の表示用 Animator と、出力 Prefab の Controller を指していません。");

            // UdonSharp は、プログラムの既定値と同じ値を裏の Udon に書かない。書かれていなければ既定値（使わない側の -1、ハッシュの 0）とみなす。
            int SavedInt(string name, int fallback) => SavedValue(effects, name, fallback);
            Require(TrackSideWired(controller, YakimaTankTrackDisplay.LeftLayer,
                        SavedInt(nameof(YakimaTankVehicleEffects.leftTrackLayer), YakimaTankTrackDisplay.UnusedLayer),
                        SavedInt(nameof(YakimaTankVehicleEffects.leftTrackState), 0), settings.leftTrackClip) &&
                    TrackSideWired(controller, YakimaTankTrackDisplay.RightLayer,
                        SavedInt(nameof(YakimaTankVehicleEffects.rightTrackLayer), YakimaTankTrackDisplay.UnusedLayer),
                        SavedInt(nameof(YakimaTankVehicleEffects.rightTrackState), 0), settings.rightTrackClip),
                "保存した Prefab の走行の演出の Udon の履帯のレイヤーと状態が、保存した Controller の左右の状態と合いません。");
        }

        /// <summary>
        /// 保存前の検査が通った表示輪の結線の 1 列（左右の転輪・回すだけの輪）。保存後に、裏の Udon の実参照と添字ごとに比べる。
        /// 輪と物理輪は、ルートからの兄弟の順番の道筋で持つ（同名の兄弟があっても、保存の前後で同じ物を指すかを比べられる）。輪のない添字は null。
        /// </summary>
        private sealed class SavedWheelExpectation
        {
            public string WheelsName;
            public string RadiiName;
            public string[] Wheels;
            public float[] Radii;

            // 転輪の列だけ。回すだけの輪の列は null。
            public string PhysicsName;
            public string CentersName;
            public string VehicleWheelsName;
            public string[] Physics;
            public Vector3[] Centers;
        }

        private static SavedWheelExpectation[] ExpectSavedWheels(GameObject root)
        {
            YakimaTankVehicleEffects effects = FindProxy<YakimaTankVehicleEffects>(root, true);
            string[] Paths(IEnumerable<Component> items) => items.Select(item => item == null ? null : SiblingPath(item.transform, root.transform)).ToArray();
            SavedWheelExpectation Row(string wheelsName, string radiiName, Transform[] wheels, float[] radii) =>
                new SavedWheelExpectation { WheelsName = wheelsName, RadiiName = radiiName, Wheels = Paths(wheels ?? new Transform[0]), Radii = (radii ?? new float[0]).ToArray() };

            SavedWheelExpectation left = Row(nameof(YakimaTankVehicleEffects.leftRoadWheels), nameof(YakimaTankVehicleEffects.leftRoadWheelRadii), effects.leftRoadWheels, effects.leftRoadWheelRadii);
            left.PhysicsName = nameof(YakimaTankVehicleEffects.leftPhysicsWheels);
            left.CentersName = nameof(YakimaTankVehicleEffects.leftRoadWheelCenters);
            left.VehicleWheelsName = nameof(YakimaTankVehicle.leftWheels);
            left.Physics = Paths(effects.leftPhysicsWheels);
            left.Centers = effects.leftRoadWheelCenters.ToArray();
            SavedWheelExpectation right = Row(nameof(YakimaTankVehicleEffects.rightRoadWheels), nameof(YakimaTankVehicleEffects.rightRoadWheelRadii), effects.rightRoadWheels, effects.rightRoadWheelRadii);
            right.PhysicsName = nameof(YakimaTankVehicleEffects.rightPhysicsWheels);
            right.CentersName = nameof(YakimaTankVehicleEffects.rightRoadWheelCenters);
            right.VehicleWheelsName = nameof(YakimaTankVehicle.rightWheels);
            right.Physics = Paths(effects.rightPhysicsWheels);
            right.Centers = effects.rightRoadWheelCenters.ToArray();
            return new[]
            {
                left, right,
                Row(nameof(YakimaTankVehicleEffects.leftExtraWheels), nameof(YakimaTankVehicleEffects.leftExtraWheelRadii), effects.leftExtraWheels, effects.leftExtraWheelRadii),
                Row(nameof(YakimaTankVehicleEffects.rightExtraWheels), nameof(YakimaTankVehicleEffects.rightExtraWheelRadii), effects.rightExtraWheels, effects.rightExtraWheelRadii)
            };
        }

        /// <summary>保存後に比べる砲口。砲身は兄弟の順番の道筋、位置はルートの座標で持つ。</summary>
        private sealed class SavedMuzzleExpectation
        {
            public string BarrelPath;
            public Vector3 Position;
        }

        /// <summary>
        /// 砲口の期待値を、設定から求め直す。生成が置いた砲口の位置を写すと、置き方の誤りごと正しいことになるため。
        /// 保存前の砲口が合わなければ、ここで止める。
        /// </summary>
        private static SavedMuzzleExpectation ExpectSavedMuzzle(YakimaTankSetupSettingsV0_8 settings, GameObject root)
        {
            YakimaTankWeaponSync weapon = FindProxy<YakimaTankWeaponSync>(root, true);
            Transform mapped = settings.FirstTurret.muzzle;
            string modelPath = AssetDatabase.GetAssetPath(settings.modelPrefab);
            Transform assigned = mapped == null
                ? null
                : weapon.barrel.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => PrefabUtility.GetCorrespondingObjectFromSourceAtPath(t, modelPath) == mapped);
            Require(mapped == null || assigned != null, "指定した砲口が、生成した砲身の下にありません。");

            Vector3 position = MuzzlePosition(weapon.barrel, assigned, root.transform);
            Require(IsMuzzleAt(weapon.muzzle, root.transform, position), "砲口の位置が、設定から求めた位置と違います。");
            return new SavedMuzzleExpectation { BarrelPath = SiblingPath(weapon.barrel, root.transform), Position = position };
        }

        private static void InspectSavedMuzzle(string path, SavedMuzzleExpectation expected)
        {
            Transform root = AssetDatabase.LoadAssetAtPath<GameObject>(path).transform;
            UdonBehaviour weapon = SavedUdon(root.gameObject, typeof(YakimaTankWeaponSync));
            var barrel = SavedValue<Transform>(weapon, nameof(YakimaTankWeaponSync.barrel), null);
            var muzzle = SavedValue<Transform>(weapon, nameof(YakimaTankWeaponSync.muzzle), null);
            Require(barrel != null && SiblingPath(barrel, root) == expected.BarrelPath && muzzle != null && muzzle.parent == barrel &&
                    IsMuzzleAt(muzzle, root, expected.Position),
                $"保存した Prefab の武器の同期の Udon の {nameof(YakimaTankWeaponSync.muzzle)} が、砲身の子の、設定から求めた砲口の位置にありません。");
        }

        private static bool IsMuzzleAt(Transform muzzle, Transform root, Vector3 position)
        {
            return Vector3.Distance(root.InverseTransformPoint(muzzle.position), position) <= 1e-3f;
        }

        /// <summary>ルートから target までの兄弟の順番の道筋。ルートの外なら null。</summary>
        private static string SiblingPath(Transform target, Transform root)
        {
            var indices = new List<int>();
            for (Transform current = target; current != root; current = current.parent)
            {
                if (current == null)
                {
                    return null;
                }

                indices.Add(current.GetSiblingIndex());
            }

            indices.Reverse();
            return string.Join("/", indices);
        }

        /// <summary>
        /// 保存した裏の Udon の値。UdonSharp はプログラムの既定値と同じ値を書かないことがあるので、記号がなければ initial とみなす。
        /// 記号があるのに読めない・型が違うときは、既定値で補わずに検査を止める（書かれていない既定値と、壊れた値を区別する）。
        /// </summary>
        private static T SavedValue<T>(UdonBehaviour udon, string name, T initial)
        {
            Require(udon != null, $"保存した Prefab に、{name} を持つ Udon がありません。");
            if (!udon.publicVariables.VariableSymbols.Contains(name))
            {
                return initial;
            }

            bool read = udon.publicVariables.TryGetVariableValue(name, out object value);
            Require(udon.publicVariables.TryGetVariableType(name, out Type declared) && declared == typeof(T) &&
                    read && value is T,
                $"保存した Prefab の {UdonSharpEditorUtility.GetUdonSharpBehaviourType(udon)?.Name} の Udon の {name} を {typeof(T).Name} として読めません（記録した型は {declared?.Name}）。");
            return (T)value;
        }

        private static UdonBehaviour SavedUdon(GameObject prefab, Type type)
        {
            return prefab.GetComponentsInChildren<UdonBehaviour>(true).FirstOrDefault(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == type);
        }

        private static bool HasReference(UdonBehaviour udon, string name)
        {
            return udon != null && udon.publicVariables.TryGetVariableValue(name, out object value) && value is Object reference && reference != null;
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}
