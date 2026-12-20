using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 生成1回分の退避・復元・再検査をまとめた手順（2C-1、RF-04・RF-11）。
    /// 変更予定の既存ファイルとメタ情報を生成前に控え、失敗時は依存順の逆
    /// （Prefab → 材質 → Controller の順で登録し、復元は登録の逆順）に復元して、
    /// この生成で新規作成した分だけを取り除く。事前に確定した素材編集・設定保存
    /// （画面経由の前段）は対象に含めず、巻き戻さない。
    /// 復元できない対象は退避先と一緒に個別に報告し、部分復元を成功と表示しない。
    /// 一時シーンと作業用参照の解放は生成側の片付け（DeferCleanup）が担う。
    /// </summary>
    internal sealed class YakimaTankGenerationTransaction
    {
        internal const string BackupRoot = "Library/YakimaTank/Backups";

        private sealed class Target
        {
            public string Path;
            public bool Existed;
            public string Backup;
            public string MetaBackup;
            public bool CountsAsPrevious;
        }

        private readonly List<Target> _targets = new List<Target>();
        private readonly Action<string> _beforeRestoreForTests;

        internal YakimaTankGenerationTransaction(Action<string> beforeRestoreForTests = null)
        {
            _beforeRestoreForTests = beforeRestoreForTests;
            // 退避先は生成要求ごとに一意にする。復元に失敗した後の再試行が、前回の正常な退避を
            // 壊れた中身で上書きしないため（前回の退避先は報告に出したまま残る）。
            BackupDirectory = BackupRoot + "/" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) +
                              "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        /// <summary>この生成要求の退避先のフォルダ（プロジェクトからの相対パス）。退避するものがあるときだけ作る。</summary>
        internal string BackupDirectory { get; }

        /// <summary>
        /// 生成の成功後に呼ぶ。この要求の退避を消す。ほかの要求の退避（復元に失敗した分）には触れない。
        /// </summary>
        internal void Complete()
        {
            DeleteBackups();
        }

        private void DeleteBackups()
        {
            try
            {
                if (Directory.Exists(BackupDirectory))
                {
                    Directory.Delete(BackupDirectory, true);
                }
            }
            catch (Exception exception)
            {
                // 退避の掃除に失敗しても、生成と復元の結果は変えない（残った退避は次の要求と衝突しない）。
                Debug.LogWarning($"YakimaTank: 退避先 {BackupDirectory} を消せませんでした: {exception.Message}");
            }
        }

        /// <summary>復元で前の中身に戻した対象があるか。</summary>
        internal bool RestoredAny { get; private set; }

        /// <summary>復元できなかった対象と理由（退避先を含む）。</summary>
        internal List<string> RestoreErrors { get; } = new List<string>();

        /// <summary>
        /// 変更予定の対象を登録し、既存ならファイルとメタ情報を控える。
        /// 登録順は依存順（素材・Controller の後に Prefab）で、復元は逆順に行う。
        /// </summary>
        internal void Register(string path, bool countsAsPrevious = false)
        {
            if (string.IsNullOrEmpty(path) || _targets.Any(target => target.Path == path))
            {
                return;
            }

            bool existed = AssetDatabase.LoadMainAssetAtPath(path) != null ||
                           File.Exists(Path.GetFullPath(path));
            var target = new Target { Path = path, Existed = existed, CountsAsPrevious = countsAsPrevious };
            if (existed)
            {
                Directory.CreateDirectory(BackupDirectory);
                string guid = AssetDatabase.AssetPathToGUID(path);
                string name = string.IsNullOrEmpty(guid)
                    ? Path.GetFileNameWithoutExtension(path)
                    : guid;
                // 同じ要求の中で名前が重ならないよう、登録順の番号を付ける。上書きはしない。
                target.Backup = BackupDirectory + "/" +
                                _targets.Count.ToString("D2", CultureInfo.InvariantCulture) + "_" + name +
                                Path.GetExtension(path);
                File.Copy(Path.GetFullPath(path), target.Backup, false);

                string metaPath = Path.GetFullPath(path) + ".meta";
                if (File.Exists(metaPath))
                {
                    target.MetaBackup = target.Backup + ".meta";
                    File.Copy(metaPath, target.MetaBackup, false);
                }
            }

            _targets.Add(target);
        }

        /// <summary>
        /// 失敗時の復元。登録の逆順に、既存物は控え（メタ情報を含む）へ戻し、
        /// 新規作成分は取り除く。中身が控えと一致する対象は触らない。
        /// 復元後は <paramref name="reinspect"/> で旧出力と参照を再検査し、
        /// 通らなければ復元失敗として報告する。
        /// </summary>
        internal void Restore(Func<string> reinspect = null)
        {
            for (int index = _targets.Count - 1; index >= 0; index--)
            {
                RestoreTarget(_targets[index]);
            }

            if (reinspect != null)
            {
                try
                {
                    string problem = reinspect();
                    if (!string.IsNullOrEmpty(problem))
                    {
                        RestoreErrors.Add("復元後の再検査: " + problem);
                    }
                }
                catch (Exception exception)
                {
                    RestoreErrors.Add("復元後の再検査: " + exception.Message);
                }
            }

            // 全部戻せたときだけ退避を消す。戻せなかった分は、報告した退避先に残して保護する。
            if (RestoreErrors.Count == 0)
            {
                DeleteBackups();
            }
        }

        private void RestoreTarget(Target target)
        {
            try
            {
                _beforeRestoreForTests?.Invoke(target.Path);
                if (!target.Existed)
                {
                    DeleteCreatedAsset(target.Path);
                    return;
                }

                if (SameContent(target.Backup, Path.GetFullPath(target.Path)) &&
                    (target.MetaBackup == null ||
                     SameContent(target.MetaBackup, Path.GetFullPath(target.Path) + ".meta")))
                {
                    // 生成で触れていない対象は戻す必要がない（前の成果物がそのまま残っている）。
                    RestoredAny = RestoredAny || target.CountsAsPrevious;
                    return;
                }

                File.Copy(target.Backup, Path.GetFullPath(target.Path), true);
                if (target.MetaBackup != null)
                {
                    File.Copy(target.MetaBackup, Path.GetFullPath(target.Path) + ".meta", true);
                }

                AssetDatabase.ImportAsset(target.Path, ImportAssetOptions.ForceUpdate);
                RestoredAny = RestoredAny || target.CountsAsPrevious;
            }
            catch (Exception exception)
            {
                string backup = target.Backup != null ? $"（退避先: {target.Backup}）" : string.Empty;
                RestoreErrors.Add($"{target.Path}: {exception.Message}{backup}");
            }
        }

        private static bool SameContent(string backup, string current)
        {
            if (backup == null || !File.Exists(backup) || !File.Exists(current))
            {
                return false;
            }

            byte[] before = File.ReadAllBytes(backup);
            byte[] after = File.ReadAllBytes(current);
            return before.Length == after.Length && before.SequenceEqual(after);
        }

        /// <summary>この生成で作ったアセットを消す。消せなければ例外にし、呼び出し側で復元失敗として報告する。</summary>
        private static void DeleteCreatedAsset(string assetPath)
        {
            if (AssetDatabase.LoadMainAssetAtPath(assetPath) == null)
            {
                return;
            }

            AssetDatabase.DeleteAsset(assetPath);
            if (AssetDatabase.LoadMainAssetAtPath(assetPath) != null ||
                File.Exists(Path.GetFullPath(assetPath)))
            {
                throw new InvalidOperationException("作ったアセットを消せませんでした。");
            }
        }
    }
}
