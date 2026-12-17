using System.Collections.Generic;
using System.IO;
using System.Linq;
using UdonSharp;
using UdonSharpEditor;
using UnityEditor;
using UnityEngine;
using VRC.Udon;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>生成で対象に何をする予定か。</summary>
    internal enum YakimaTankGenerationChangeKind
    {
        Create,
        Update,
        Remove
    }

    /// <summary>生成で触る対象の種別。</summary>
    internal enum YakimaTankGenerationTargetKind
    {
        Prefab,
        TrackController,
        Material,
        Hierarchy,
        Settings,
        TrackClip,
        TrackRecipe
    }

    /// <summary>既存の出力 Prefab の帰属。</summary>
    internal enum YakimaTankGenerationOwnership
    {
        /// <summary>出力先に Prefab がない。</summary>
        None,

        /// <summary>このツールで生成した Prefab（車両の Udon を持つ）。その場で更新する。</summary>
        Generated,

        /// <summary>このツールで作っていない Prefab。上書きしない。</summary>
        Other
    }

    /// <summary>作成・更新・除去の候補 1 件。対象はアセットのパスか、Prefab の中の階層名。</summary>
    internal sealed class YakimaTankGenerationChange
    {
        internal YakimaTankGenerationChange(
            YakimaTankGenerationChangeKind kind, YakimaTankGenerationTargetKind target, string path)
        {
            Kind = kind;
            Target = target;
            Path = path;
        }

        public YakimaTankGenerationChangeKind Kind { get; }
        public YakimaTankGenerationTargetKind Target { get; }
        public string Path { get; }

        public override string ToString()
        {
            return $"{Kind} {Target} {Path}";
        }
    }

    /// <summary>生成を止める競合 1 件（出力先に別物がある等）。</summary>
    internal sealed class YakimaTankGenerationConflict
    {
        internal YakimaTankGenerationConflict(string path, string message)
        {
            Path = path;
            Message = message;
        }

        public string Path { get; }
        public string Message { get; }

        public override string ToString()
        {
            return $"{Path}: {Message}";
        }
    }

    /// <summary>
    /// 生成の実行前の計画（変更予定と診断）。画面の生成前表示と Editor 連携の事前確認が、同じ計画を見るための共通の形。
    /// 計画の作成はアセットへ書き込まない。書き込み経路そのものは今までどおり
    /// <see cref="YakimaTankSetupService.Generate"/>（画面経由は前段の
    /// <see cref="YakimaTankTrackClipSetup.GenerateVehicle"/>）で、計画はその判定を先に読める形にしたもの。
    /// 公開範囲は Editor アセンブリ内の internal を基本とし、読む項目だけを見せる。計画を書き換える操作は公開しない。
    /// </summary>
    internal sealed class YakimaTankGenerationPlan
    {
        private YakimaTankGenerationPlan(
            IReadOnlyList<SetupDiagnostic> diagnostics,
            string outputPath,
            bool outputExists,
            YakimaTankGenerationOwnership ownership,
            IReadOnlyList<YakimaTankGenerationChange> changes,
            IReadOnlyList<YakimaTankGenerationConflict> conflicts,
            IReadOnlyList<YakimaTankGenerationChange> frontStageWrites)
        {
            Diagnostics = diagnostics;
            OutputPath = outputPath;
            OutputExists = outputExists;
            Ownership = ownership;
            Changes = changes;
            Conflicts = conflicts;
            FrontStageWrites = frontStageWrites;
        }

        /// <summary>検証の診断（<see cref="YakimaTankSetupValidator.Validate"/> と同じ並び）。</summary>
        public IReadOnlyList<SetupDiagnostic> Diagnostics { get; }

        /// <summary>出力 Prefab のパス（設定がなければ null）。</summary>
        public string OutputPath { get; }

        /// <summary>出力先に既存の Prefab があるか。</summary>
        public bool OutputExists { get; }

        /// <summary>既存の出力 Prefab の帰属。</summary>
        public YakimaTankGenerationOwnership Ownership { get; }

        /// <summary>作成・更新・除去の候補。実際に生成したときの <see cref="SetupResult"/> の記録と対応する。</summary>
        public IReadOnlyList<YakimaTankGenerationChange> Changes { get; }

        /// <summary>生成を止める競合。診断の Error とは別に、出力先の占有をここにも出す。</summary>
        public IReadOnlyList<YakimaTankGenerationConflict> Conflicts { get; }

        /// <summary>
        /// 画面経由の前段で書き込むもの（設定の保存、履帯クリップ素材とレシピ）。
        /// 後段の生成が失敗しても前段は戻らないので、生成本体の候補とは分けて持つ。直接生成の計画では空。
        /// </summary>
        public IReadOnlyList<YakimaTankGenerationChange> FrontStageWrites { get; }

        /// <summary>書き込んでよいか。診断に Error があるか、競合があれば false。</summary>
        public bool CanWrite => !YakimaTankSetupValidator.HasErrors(Diagnostics) && Conflicts.Count == 0;

        /// <summary>計画を決定的な文字列にする（同じ入力で同じ計画になることの確認と、表示に使う）。</summary>
        public string Describe()
        {
            var lines = new List<string>
            {
                $"Output: {OutputPath} exists={OutputExists} ownership={Ownership} canWrite={CanWrite}"
            };
            lines.AddRange(Diagnostics.Select(d => $"Diagnostic {d.Severity} {d.Field}: {d.Message}"));
            lines.AddRange(FrontStageWrites.Select(c => $"FrontStage {c}"));
            lines.AddRange(Changes.Select(c => $"Change {c}"));
            lines.AddRange(Conflicts.Select(c => $"Conflict {c}"));
            return string.Join("\n", lines);
        }

        /// <summary>
        /// 設定から計画を作る（何も書かない）。前段の書き込みと、前段だけが知る診断・競合は呼び出し側が渡す。
        /// </summary>
        internal static YakimaTankGenerationPlan Create(
            YakimaTankSetupSettingsV0_8 settings,
            IReadOnlyList<YakimaTankGenerationChange> frontStageWrites = null,
            IReadOnlyList<SetupDiagnostic> extraDiagnostics = null,
            IReadOnlyList<YakimaTankGenerationConflict> extraConflicts = null)
        {
            var diagnostics = YakimaTankSetupValidator.Validate(settings);
            if (extraDiagnostics != null)
            {
                diagnostics.AddRange(extraDiagnostics);
            }

            string path = settings != null ? settings.outputPrefabPath : null;
            var changes = new List<YakimaTankGenerationChange>();
            var conflicts = new List<YakimaTankGenerationConflict>();
            if (extraConflicts != null)
            {
                conflicts.AddRange(extraConflicts);
            }

            GameObject existing = string.IsNullOrEmpty(path)
                ? null
                : AssetDatabase.LoadAssetAtPath<GameObject>(path);
            bool exists = existing != null;
            YakimaTankGenerationOwnership ownership = !exists
                ? YakimaTankGenerationOwnership.None
                : HasUdon<YakimaTankVehicle>(existing)
                    ? YakimaTankGenerationOwnership.Generated
                    : YakimaTankGenerationOwnership.Other;

            if (!string.IsNullOrEmpty(path))
            {
                if (!exists && File.Exists(Path.GetFullPath(path)))
                {
                    conflicts.Add(new YakimaTankGenerationConflict(
                        path, "出力先に Prefab ではないファイルがあります。"));
                }

                if (ownership == YakimaTankGenerationOwnership.Other)
                {
                    conflicts.Add(new YakimaTankGenerationConflict(
                        path, "出力先に、このツールで作っていない Prefab があります。上書きしません。"));
                }

                string controllerPath = YakimaTankTrackDisplay.ControllerPath(path);
                string claim = YakimaTankTrackDisplay.ClaimProblem(
                    controllerPath, existing, settings != null ? settings.modelPrefab : null);
                if (claim != null)
                {
                    conflicts.Add(new YakimaTankGenerationConflict(controllerPath, claim));
                }

                changes.Add(new YakimaTankGenerationChange(
                    exists ? YakimaTankGenerationChangeKind.Update : YakimaTankGenerationChangeKind.Create,
                    YakimaTankGenerationTargetKind.Prefab, path));
                changes.Add(new YakimaTankGenerationChange(
                    AssetDatabase.LoadMainAssetAtPath(controllerPath) != null
                        ? YakimaTankGenerationChangeKind.Update
                        : YakimaTankGenerationChangeKind.Create,
                    YakimaTankGenerationTargetKind.TrackController, controllerPath));

                // 単色材質3種は、なければ作り、あれば色を保って使い回す（更新しない）。
                string folder = Path.GetDirectoryName(path)?.Replace(Path.DirectorySeparatorChar, '/');
                foreach (string name in new[]
                         {
                             YakimaTankSetupService.ShellMaterialName,
                             YakimaTankSetupService.HealthBackMaterialName,
                             YakimaTankSetupService.HealthFillMaterialName
                         })
                {
                    string materialPath = folder + "/" + name;
                    if (AssetDatabase.LoadMainAssetAtPath(materialPath) == null)
                    {
                        changes.Add(new YakimaTankGenerationChange(
                            YakimaTankGenerationChangeKind.Create,
                            YakimaTankGenerationTargetKind.Material, materialPath));
                    }
                }

                if (settings != null)
                {
                    changes.AddRange(HierarchyChanges(settings, existing));
                }
            }

            return new YakimaTankGenerationPlan(
                diagnostics, path, exists, ownership, changes, conflicts,
                frontStageWrites ?? new YakimaTankGenerationChange[0]);
        }

        /// <summary>ルートに指定の Udon があるか（proxy は作らない）。</summary>
        private static bool HasUdon<T>(GameObject root) where T : UdonSharpBehaviour
        {
            return root != null && root.GetComponents<UdonBehaviour>()
                .Any(b => UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(T));
        }

        /// <summary>
        /// Prefab の中の主な階層・部品の候補。既存の出力があれば、その中を見て作成か更新かを分ける。
        /// 生成の記録（<see cref="SetupResult.Created"/>／<see cref="SetupResult.Updated"/>）と同じ名前で出す。
        /// </summary>
        private static IEnumerable<YakimaTankGenerationChange> HierarchyChanges(
            YakimaTankSetupSettingsV0_8 settings, GameObject existing)
        {
            Transform root = existing != null ? existing.transform : null;

            bool HasChild(string name)
            {
                return root != null && root.Find(name) != null;
            }

            bool HasDeep(string name)
            {
                return root != null && root.GetComponentsInChildren<Transform>(true).Any(t => t.name == name);
            }

            YakimaTankGenerationChange Change(string path, bool present)
            {
                return new YakimaTankGenerationChange(
                    present ? YakimaTankGenerationChangeKind.Update : YakimaTankGenerationChangeKind.Create,
                    YakimaTankGenerationTargetKind.Hierarchy, path);
            }

            yield return Change("Rigidbody", root != null && existing.GetComponent<Rigidbody>() != null);
            yield return Change(YakimaTankSetupService.ModelName, HasChild(YakimaTankSetupService.ModelName));
            yield return Change(
                YakimaTankSetupService.CollidersName + "/" + YakimaTankSetupService.BodyColliderName,
                HasChild(YakimaTankSetupService.CollidersName + "/" + YakimaTankSetupService.BodyColliderName));
            yield return Change(YakimaTankSetupService.ControlsName, HasChild(YakimaTankSetupService.ControlsName));
            yield return Change(YakimaTankSetupService.BoardingName, HasChild(YakimaTankSetupService.BoardingName));
            yield return Change(YakimaTankSetupService.SeatAnchorName, HasDeep(YakimaTankSetupService.SeatAnchorName));
            yield return Change(YakimaTankSetupService.SeatName, HasChild(YakimaTankSetupService.SeatName));
            yield return Change(nameof(YakimaTankVehicle),
                root != null && HasUdon<YakimaTankVehicle>(existing));
            yield return Change(nameof(YakimaTankVehicleSync),
                HasUdon<YakimaTankVehicleSync>(existing));
            yield return Change(YakimaTankSetupService.WeaponName, HasChild(YakimaTankSetupService.WeaponName));
            yield return Change(YakimaTankSetupService.MuzzleName, HasDeep(YakimaTankSetupService.MuzzleName));

            int shells = YakimaTankSetupMath.ShellCount(settings.shellLifetime, settings.reloadTime);
            for (int index = 0; index < shells; index++)
            {
                string shellPath = YakimaTankSetupService.WeaponName + "/" +
                                   YakimaTankSetupService.ShellsName + "/Shell" + index;
                yield return Change(shellPath, HasChild(shellPath));
            }

            // 余りの砲弾は生成で除く（入れ子の Prefab の中は除かない）。
            Transform container = root != null
                ? root.Find(YakimaTankSetupService.WeaponName + "/" + YakimaTankSetupService.ShellsName)
                : null;
            if (container != null)
            {
                foreach (Transform extra in container.Cast<Transform>()
                             .Where(t => !PrefabUtility.IsPartOfPrefabInstance(t)).Skip(shells))
                {
                    yield return new YakimaTankGenerationChange(
                        YakimaTankGenerationChangeKind.Remove,
                        YakimaTankGenerationTargetKind.Hierarchy,
                        YakimaTankSetupService.WeaponName + "/" + YakimaTankSetupService.ShellsName + "/" + extra.name);
                }
            }

            yield return Change(YakimaTankSetupService.HitboxName, HasChild(YakimaTankSetupService.HitboxName));
            yield return Change(YakimaTankSetupService.TurretHitboxName, HasDeep(YakimaTankSetupService.TurretHitboxName));
            yield return Change(YakimaTankSetupService.HealthBarName, HasChild(YakimaTankSetupService.HealthBarName));
            yield return Change(nameof(YakimaTankLife),
                HasUdon<YakimaTankLife>(existing));
            yield return Change(YakimaTankSetupService.EffectsName, HasChild(YakimaTankSetupService.EffectsName));
            yield return Change(
                YakimaTankSetupService.EffectsName + "/" + YakimaTankSetupService.EngineSoundName,
                HasChild(YakimaTankSetupService.EffectsName + "/" + YakimaTankSetupService.EngineSoundName));
            yield return Change(YakimaTankSetupService.TrackAnimatorName,
                root != null && existing.GetComponent<Animator>() != null);

            // 演出は素材があるときだけ置き、なければ前の生成の物を除く。
            foreach (var optional in OptionalEffects(settings))
            {
                bool present = HasDeep(optional.name);
                if (optional.needed || present)
                {
                    yield return new YakimaTankGenerationChange(
                        !optional.needed
                            ? YakimaTankGenerationChangeKind.Remove
                            : present
                                ? YakimaTankGenerationChangeKind.Update
                                : YakimaTankGenerationChangeKind.Create,
                        YakimaTankGenerationTargetKind.Hierarchy, optional.path);
                }
            }
        }

        private static IEnumerable<(string path, string name, bool needed)> OptionalEffects(
            YakimaTankSetupSettingsV0_8 settings)
        {
            string firePath = YakimaTankSetupService.MuzzleName + "/" + YakimaTankSetupService.FireEffectsName;
            yield return (firePath, YakimaTankSetupService.FireEffectsName,
                settings.muzzleFlashPrefab != null || settings.fireClip != null);
            yield return (firePath + "/" + YakimaTankSetupService.FlashName,
                YakimaTankSetupService.FlashName, settings.muzzleFlashPrefab != null);
            yield return (firePath + "/" + YakimaTankSetupService.FireSoundName,
                YakimaTankSetupService.FireSoundName, settings.fireClip != null);
            yield return (YakimaTankSetupService.EffectsName + "/" + YakimaTankSetupService.ImpactsName,
                YakimaTankSetupService.ImpactsName, settings.impactEffectPrefab != null);
            yield return (YakimaTankSetupService.EffectsName + "/" + YakimaTankSetupService.DestroyedEffectName,
                YakimaTankSetupService.DestroyedEffectName, settings.destroyedEffectPrefab != null);
            yield return (YakimaTankSetupService.EffectsName + "/" + YakimaTankSetupService.DestroyedBurstName,
                YakimaTankSetupService.DestroyedBurstName, settings.destroyedBurstPrefab != null);
        }
    }
}
