using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>出力先に残っている物 1 つ。</summary>
    internal sealed class YakimaTankOccupant
    {
        internal string Path;
        internal string Kind;

        /// <summary>作った設定アセットのパス。分からなければ null。</summary>
        internal string Owner;

        /// <summary>リセットで消さない理由。消してよければ null。</summary>
        internal string KeepReason;
    }

    /// <summary>リセットの結果。一部だけ消えたときも失敗。</summary>
    internal sealed class YakimaTankOutputResetResult
    {
        /// <summary>失敗の理由と次の操作。出力先が空いたことまで確かめられたら null。</summary>
        internal string Error;

        internal IReadOnlyList<string> Removed = new string[0];
        internal IReadOnlyList<string> Remaining = new string[0];
        internal bool Succeeded => Error == null;
    }

    /// <summary>
    /// 出力先が使用中の理由と、生成物（出力 Prefab と履帯の表示用 Controller）のリセット（12-30 の SPEC の 1.2）。
    /// 持ち主を確かめられない物が 1 つでもあれば、何も消さない。片方だけを消すと、残りの持ち主を確かめる手がかりがなくなるため。
    /// 単色の材質は、同じフォルダの別の車両と共用なので対象にしない。
    /// </summary>
    internal sealed class YakimaTankOutputOccupancy
    {
        /// <summary>試験で、OS のごみ箱へ移す代わりに呼ぶ処理。</summary>
        internal static Func<string, bool> TrashForTests;

        private string _signature;
        private string _problem;

        private YakimaTankOutputOccupancy(Settings target, string outputPath)
        {
            Target = target;
            OutputPath = outputPath;
        }

        internal Settings Target { get; }
        internal string OutputPath { get; }

        /// <summary>残っている物。Prefab、Controller の順。</summary>
        internal IReadOnlyList<YakimaTankOccupant> Files { get; private set; } = new YakimaTankOccupant[0];

        /// <summary>同じ出力先を持つ、別の設定アセットのパス。まだ生成していない設定も含む。</summary>
        internal IReadOnlyList<string> Reservations { get; private set; } = new string[0];

        /// <summary>開いているシーンで、残っている Prefab を使っている配置。</summary>
        internal IReadOnlyList<string> Placements { get; private set; } = new string[0];

        internal bool IsFree => Files.Count == 0 && Reservations.Count == 0 && _problem == null;

        internal bool CanReset => _problem == null && Files.Count > 0 && Files.All(file => file.KeepReason == null);

        /// <summary>出力先を調べる（何も書かない）。</summary>
        internal static YakimaTankOutputOccupancy Evaluate(Settings target, string outputPath)
        {
            var result = new YakimaTankOutputOccupancy(target, outputPath);
            try
            {
                Settings[] all = AllSettings();
                result.Reservations = ReservedBy(all, target, outputPath);
                if (Targets(outputPath).Any(Exists))
                {
                    result.Inspect(all);
                }

                result._signature = string.Join("\n", result.Files.Select(file =>
                        $"{file.Path}|{AssetDatabase.AssetPathToGUID(file.Path)}|{YakimaTankSetupService.FileHash(file.Path)}|{file.Owner}|{file.KeepReason}")
                    .Concat(result.Reservations).Concat(result.Placements));
            }
            catch (Exception exception)
            {
                result._problem = $"出力先が空いているか確かめられません（{exception.Message}）。別の出力先にしてください。";
            }

            return result;
        }

        /// <summary>空いているか。空きの候補を続けて探すときに、持ち主まで調べないための軽い判定。</summary>
        internal static bool IsFreePath(Settings target, string outputPath)
        {
            return !Targets(outputPath).Any(Exists) && ReservedBy(AllSettings(), target, outputPath).Length == 0;
        }

        /// <summary>使用中の理由と、次にできること。</summary>
        internal string Describe()
        {
            if (_problem != null)
            {
                return _problem;
            }

            var lines = new List<string>();
            foreach (YakimaTankOccupant file in Files)
            {
                lines.Add($"残っている{file.Kind}：{file.Path}（{OwnerText(file)}）" + (file.KeepReason == null ? string.Empty : "\n　消せない理由：" + file.KeepReason));
            }

            lines.AddRange(Reservations.Select(user => $"別の設定（{user}）が同じ出力先を使っています。"));
            if (CanReset)
            {
                lines.Add("この設定の生成物なので、リセットで消せます。");
            }
            else if (Files.Count > 0)
            {
                lines.Add("消せない物があるので、リセットでは何も消しません。理由を確かめるか、別の出力先にしてください。");
            }

            if (Reservations.Count > 0)
            {
                lines.Add("別の出力先にするか、その設定の出力先を変えてください。");
            }

            return string.Join("\n", lines);
        }

        /// <summary>リセットの前に見せる、対象と影響。</summary>
        internal string Confirmation()
        {
            string List(IReadOnlyList<string> items) => items.Count == 0 ? "なし" : string.Join("\n", items);
            return "次の生成物をごみ箱へ移します。\n" + string.Join("\n", Files.Select(file => $"{file.Path}\n　作った設定：{file.Owner}")) +
                   "\n\n同じ出力先を使う別の設定：" + List(Reservations) +
                   "\n\n開いているシーンの配置（Prefab を消すと参照切れになります）：" + List(Placements) +
                   "\n\n生成の後に Prefab へ手で足した物も一緒に移ります。閉じているシーンと、ほかのアセットからの参照は調べていません。設定の値・元のモデル・共用の材質は残します。Undo では戻せません。戻すときは、ごみ箱から .meta と一緒に戻してください。";
        }

        /// <summary>
        /// 確認した生成物をごみ箱へ移す。押した時点で調べ直し、見せた内容と違えば何も消さない。
        /// Controller を先に移す。Prefab のラベルだけが持ち主の手がかりのとき、途中で失敗してもやり直せるようにするため。
        /// </summary>
        internal static YakimaTankOutputResetResult Reset(YakimaTankOutputOccupancy shown)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return Refuse(shown, "Play 中はリセットできません。");
            }

            // 開いたまま消すと、保存していない編集も失う。
            PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && string.Equals(stage.assetPath, shown.OutputPath, StringComparison.OrdinalIgnoreCase))
            {
                return Refuse(shown, "出力 Prefab を編集画面で開いています。閉じてからやり直してください。");
            }

            YakimaTankOutputOccupancy current = Evaluate(shown.Target, shown.OutputPath);
            if (current._problem != null)
            {
                return Refuse(shown, current._problem);
            }

            if (shown.Target == null || current._signature != shown._signature)
            {
                return Refuse(current, "確認の後に、出力先の状態が変わりました。確かめ直してください。");
            }

            if (!current.CanReset)
            {
                return Refuse(current, current.Describe());
            }

            string failure = null;
            foreach (YakimaTankOccupant file in current.Files.Reverse())
            {
                failure = MoveToTrash(file.Path);
                if (failure != null)
                {
                    break;
                }
            }

            YakimaTankOutputOccupancy after = Evaluate(shown.Target, shown.OutputPath);
            var result = new YakimaTankOutputResetResult
            {
                Removed = current.Files.Select(file => file.Path).Where(path => !Exists(path)).ToArray(),
                Remaining = current.Files.Select(file => file.Path).Where(Exists).ToArray()
            };
            if (result.Remaining.Count > 0)
            {
                result.Error = $"{failure ?? "ファイルが残っています。"}\n残っているファイル：{string.Join("、", result.Remaining)}\n" +
                               "ファイルを開いているソフトがあれば閉じて、もう一度リセットするか、Project で手で消してください。設定の値は変えていません。";
            }
            else if (!after.IsFree)
            {
                result.Error = "生成物は消えましたが、出力先はまだ使用中です。\n" + after.Describe();
            }

            return result;
        }

        private static YakimaTankOutputResetResult Refuse(YakimaTankOutputOccupancy occupancy, string reason)
        {
            string[] remaining = occupancy.Files.Select(file => file.Path).ToArray();
            return new YakimaTankOutputResetResult
            {
                Error = reason + "\n何も消していません。" + (remaining.Length == 0 ? string.Empty : "残っているファイル：" + string.Join("、", remaining)),
                Remaining = remaining
            };
        }

        /// <summary>移せたら null、移せなければ理由。報告ではなく、実体が消えたかで決める。</summary>
        private static string MoveToTrash(string path)
        {
            string reason = "ごみ箱へ移せませんでした。";
            try
            {
                if (TrashForTests != null ? TrashForTests(path) : AssetDatabase.MoveAssetToTrash(path))
                {
                    reason = "ごみ箱へ移した後も、ファイルが残っています。";
                }
            }
            catch (Exception exception)
            {
                reason = $"ごみ箱へ移せませんでした（{exception.Message}）。";
            }

            return Exists(path) ? $"{path}：{reason}" : null;
        }

        private static bool Exists(string path)
        {
            return AssetDatabase.LoadMainAssetAtPath(path) != null || File.Exists(Path.GetFullPath(path));
        }

        private static string[] Targets(string outputPath)
        {
            return new[] { outputPath, YakimaTankTrackDisplay.ControllerPath(outputPath) }.Where(path => !string.IsNullOrEmpty(path)).ToArray();
        }

        private static Settings[] AllSettings()
        {
            return AssetDatabase.FindAssets("t:" + nameof(YakimaTankSetupSettingsV0_8)).Select(LoadSettings).Where(settings => settings != null).ToArray();
        }

        /// <summary>まだ生成していない設定も、同じ出力先を予約している。後から生成した方が、もう一方の車両を上書きしかねない。</summary>
        private static string[] ReservedBy(Settings[] all, Settings target, string outputPath)
        {
            return all
                .Where(other => other != target && !string.IsNullOrEmpty(outputPath) &&
                                string.Equals(other.outputPrefabPath, outputPath, StringComparison.OrdinalIgnoreCase))
                .Select(AssetDatabase.GetAssetPath).ToArray();
        }

        /// <summary>手で入れたパスは、大文字と小文字が実体と違うことがある。使用と配置を見逃さないよう、AssetDatabase のパスに揃える。</summary>
        private static string ActualPath(string path)
        {
            string actual = AssetDatabase.GUIDToAssetPath(AssetDatabase.AssetPathToGUID(path));
            return string.IsNullOrEmpty(actual) ? path : actual;
        }

        private string OwnerText(YakimaTankOccupant file)
        {
            return file.Owner == null ? "作った設定は不明"
                : file.Owner == AssetDatabase.GetAssetPath(Target) ? "この設定が作った物"
                : "作った設定：" + file.Owner;
        }

        private void Inspect(Settings[] all)
        {
            var files = new List<YakimaTankOccupant>();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(OutputPath);
            string[] prefabOwners = new string[0];
            foreach (string target in Targets(OutputPath).Where(Exists))
            {
                bool isPrefab = target == OutputPath;
                string path = ActualPath(target);
                var file = new YakimaTankOccupant { Path = path, Kind = isPrefab ? "出力 Prefab" : "履帯の表示用 Controller" };
                files.Add(file);
                string[] owners;
                if (isPrefab)
                {
                    file.KeepReason = prefab == null ? "Unity が Prefab として読めないファイルです。要らなければ手で消してください。"
                        : !YakimaTankGenerationPlan.IsGeneratedVehicle(prefab) ? "このツールで作った車両ではありません。中身を確かめ、要らなければ手で消してください。"
                        : null;
                    if (file.KeepReason == null)
                    {
                        prefabOwners = YakimaTankGenerationPlan.AdoptedSettings(prefab);
                        if (prefabOwners.Length == 0)
                        {
                            prefabOwners = YakimaTankOutputRecord.FindOwners(path);
                        }
                    }

                    owners = prefabOwners;
                }
                else
                {
                    var controller = AssetDatabase.LoadMainAssetAtPath(path) as AnimatorController;
                    string edited = controller == null ? null : YakimaTankTrackDisplay.UnmanagedEdit(controller);
                    file.KeepReason = controller == null ? "Unity が Controller として読めないファイルです。要らなければ手で消してください。"
                        : edited != null ? $"生成で作る形から変わっています（{edited}）。手で編集した内容を消さないので、残すなら移し、要らなければ手で消してください。"
                        : null;
                    Animator user = prefab == null ? null : prefab.GetComponent<Animator>();
                    owners = controller == null ? new string[0]
                        : prefabOwners.Length > 0 && user != null && user.runtimeAnimatorController == controller ? prefabOwners
                        : YakimaTankOutputRecord.FindOwners(path);
                }

                FindOwner(file, owners);
                if (file.KeepReason == null)
                {
                    Settings source = all.Append(Target).FirstOrDefault(settings => settings != null && Uses(settings, path));
                    file.KeepReason = source == null ? null : $"設定（{AssetDatabase.GetAssetPath(source)}）が素材として使っています。使っている間は消さないでください。";
                }
            }

            Files = files;
            Placements = prefab == null ? new string[0] : YakimaTankGenerationPlan.PlacementReferencesFor(ActualPath(OutputPath));
        }

        private void FindOwner(YakimaTankOccupant file, string[] guids)
        {
            Settings[] owners = guids.Select(LoadSettings).Where(settings => settings != null).ToArray();
            file.Owner = owners.Length == 0 ? null : string.Join("、", owners.Select(AssetDatabase.GetAssetPath));
            if (file.KeepReason != null)
            {
                return;
            }

            if (owners.Length == 0)
            {
                file.KeepReason = guids.Length == 0
                    ? "どの設定が作ったか、対応のラベルでも生成の記録でも確かめられません。要らなければ手で消してください。"
                    : "作った設定アセットが、もうありません。要らなければ手で消してください。";
            }
            else if (owners.Any(owner => owner != Target))
            {
                file.KeepReason = $"ほかの設定（{string.Join("、", owners.Where(owner => owner != Target).Select(AssetDatabase.GetAssetPath))}）の生成物です。消すなら、その設定を開いてリセットしてください。";
            }
        }

        private static Settings LoadSettings(string guid)
        {
            return AssetDatabase.LoadAssetAtPath<Settings>(AssetDatabase.GUIDToAssetPath(guid));
        }

        /// <summary>設定に割り当てた素材か、その素材が使う物か。設定のファイルではなく今の値から調べ、保存していない割り当ても見る。</summary>
        private static bool Uses(Settings settings, string path)
        {
            var assigned = new HashSet<string>();
            SerializedProperty property = new SerializedObject(settings).GetIterator();
            while (property.Next(true))
            {
                if (property.propertyType == SerializedPropertyType.ObjectReference && property.objectReferenceValue != null)
                {
                    assigned.Add(AssetDatabase.GetAssetPath(property.objectReferenceValue));
                }
            }

            assigned.Remove(string.Empty);
            return AssetDatabase.GetDependencies(assigned.ToArray(), true).Contains(path);
        }
    }
}
