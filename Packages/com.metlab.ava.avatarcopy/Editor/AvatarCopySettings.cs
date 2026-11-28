// v1.0.1
// 「アバター専用コピーをつくるやつ」の設定データおよび保存・読込・命名ユーティリティ。
// v1.0.1: アバター親フォルダ未存在時のフォールバック先を定数化（配布版での保存先切替に対応）。
// 設定は ProjectSettings/MET_AvatarCopySettings.json に保存される（Assets フォルダを汚さない）。

using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Metlab.AvatarCopy
{
    /// <summary>
    /// コピーしたファイル名の付け方。
    /// </summary>
    public enum AssetNamingMode
    {
        /// <summary>元の名前のまま（例: ジャンバー）</summary>
        Original = 0,
        /// <summary>アバターの1文字目_元の名前（例: I_ジャンバー）</summary>
        InitialPrefix = 1,
        /// <summary>アバター名_元の名前（例: IncomeMary_ジャンバー）</summary>
        AvatarNamePrefix = 2,
        /// <summary>カスタム書式（{avatar}, {initial}, {name} を使用）</summary>
        Custom = 3,
    }

    /// <summary>
    /// ツール全体の設定データ。
    /// </summary>
    [Serializable]
    public class AvatarCopySettings
    {
        public const string DefaultAvatarRootFullWidth = "Assets/!　マイアバター";
        public const string DefaultAvatarRootHalfWidth = "Assets/! マイアバター";
        public const string FallbackAvatarRoot = "Assets/MetlabGenerated/アバター専用コピーをつくるやつ";
        private const string SettingsFilePath = "ProjectSettings/MET_AvatarCopySettings.json";

        // --- パス設定 ---
        public string avatarRootPath = DefaultAvatarRootFullWidth;
        public string subFolderName = "Outfits";
        public bool createMaterialsSubFolder = true;

        // --- 命名設定 ---
        public AssetNamingMode namingMode = AssetNamingMode.Original;
        public string customNameFormat = "{initial}_{name}";
        public bool uppercaseInitial = true;
        public bool avoidDuplicatePrefix = true;
        public bool applyNamingToFolder = false;

        // --- コピー対象オプション ---
        public bool copyTextures = false;
        public bool copyMaterialAnimations = false;
        public bool skipAssetsAlreadyInAvatarFolder = true;

        // --- 前回の作業状態 ---
        public string selectedAvatarName = "";
        public bool instantiateToSceneAfterCopy = false;
        public bool saveDirectlyUnderAvatarFolder = false;
        public bool createPrefabWhenIsolatingScene = true;

        private static AvatarCopySettings _cached;

        /// <summary>
        /// 設定を読み込む（キャッシュがあればそれを返す）。
        /// </summary>
        public static AvatarCopySettings Load()
        {
            if (_cached != null) return _cached;

            AvatarCopySettings settings = null;
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    string json = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        settings = JsonUtility.FromJson<AvatarCopySettings>(json);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[アバター専用コピー] 設定の読み込みに失敗したため初期値を使用します: {ex.Message}");
            }

            if (settings == null)
            {
                settings = new AvatarCopySettings();
                settings.avatarRootPath = DetectDefaultAvatarRootPath();
                settings.Save();
            }
            else
            {
                settings.avatarRootPath = NormalizeAssetPath(settings.avatarRootPath);
                if (string.IsNullOrEmpty(settings.avatarRootPath))
                {
                    settings.avatarRootPath = DetectDefaultAvatarRootPath();
                }
            }

            _cached = settings;
            return _cached;
        }

        /// <summary>
        /// 設定を ProjectSettings へ JSON 保存する。
        /// </summary>
        public void Save()
        {
            try
            {
                avatarRootPath = NormalizeAssetPath(avatarRootPath);
                string dir = Path.GetDirectoryName(SettingsFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonUtility.ToJson(this, true);
                File.WriteAllText(SettingsFilePath, json, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[アバター専用コピー] 設定の保存に失敗しました: {ex.Message}");
            }
        }

        /// <summary>
        /// 設定を初期値へ戻す。
        /// </summary>
        public void ResetToDefault()
        {
            avatarRootPath = DetectDefaultAvatarRootPath();
            subFolderName = "Outfits";
            createMaterialsSubFolder = true;
            namingMode = AssetNamingMode.Original;
            customNameFormat = "{initial}_{name}";
            uppercaseInitial = true;
            avoidDuplicatePrefix = true;
            applyNamingToFolder = false;
            copyTextures = false;
            copyMaterialAnimations = false;
            skipAssetsAlreadyInAvatarFolder = true;
            instantiateToSceneAfterCopy = false;
            saveDirectlyUnderAvatarFolder = false;
            createPrefabWhenIsolatingScene = true;
            Save();
        }

        /// <summary>
        /// 既存プロジェクト内のアバター親フォルダを自動検出する。
        /// </summary>
        public static string DetectDefaultAvatarRootPath()
        {
            if (AssetDatabase.IsValidFolder(DefaultAvatarRootFullWidth))
                return DefaultAvatarRootFullWidth;
            if (AssetDatabase.IsValidFolder(DefaultAvatarRootHalfWidth))
                return DefaultAvatarRootHalfWidth;
            return FallbackAvatarRoot;
        }

        /// <summary>
        /// 選択中アバターのルートフォルダパス（例: Assets/!　マイアバター/IncomeMary）を返す。
        /// </summary>
        public string GetAvatarFolderPath(string avatarName)
        {
            string root = NormalizeAssetPath(avatarRootPath);
            string safeAvatar = SanitizeFileName(avatarName);
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(safeAvatar))
                return "";
            return $"{root}/{safeAvatar}";
        }

        /// <summary>
        /// アイテムの保存先ベースフォルダ（サブフォルダ込み）を返す。
        /// </summary>
        public string GetItemParentFolderPath(string avatarName, bool forceDirectUnderAvatar = false)
        {
            string avatarFolder = GetAvatarFolderPath(avatarName);
            if (string.IsNullOrEmpty(avatarFolder))
                return "";

            if (forceDirectUnderAvatar || string.IsNullOrWhiteSpace(subFolderName))
                return avatarFolder;

            string safeSub = NormalizeRelativeSubPath(subFolderName);
            if (string.IsNullOrEmpty(safeSub))
                return avatarFolder;

            return $"{avatarFolder}/{safeSub}";
        }

        /// <summary>
        /// アバター名の先頭1文字を取得する。
        /// </summary>
        public string GetAvatarInitial(string avatarName)
        {
            if (string.IsNullOrWhiteSpace(avatarName))
                return "";

            string trimmed = avatarName.Trim();
            foreach (char c in trimmed)
            {
                if (!char.IsWhiteSpace(c))
                {
                    string s = c.ToString();
                    return uppercaseInitial ? s.ToUpperInvariant() : s;
                }
            }
            return "";
        }

        /// <summary>
        /// 現在の命名設定に基づいてアセット名（拡張子なし）を整形する。
        /// </summary>
        public string FormatAssetName(string avatarName, string originalName)
        {
            string safeOriginal = SanitizeFileName(originalName);
            if (string.IsNullOrEmpty(safeOriginal))
                safeOriginal = "Asset";

            string safeAvatar = SanitizeFileName(avatarName);
            string initial = GetAvatarInitial(safeAvatar);

            switch (namingMode)
            {
                case AssetNamingMode.Original:
                    return safeOriginal;

                case AssetNamingMode.InitialPrefix:
                {
                    if (string.IsNullOrEmpty(initial)) return safeOriginal;
                    string prefix = initial + "_";
                    if (avoidDuplicatePrefix && safeOriginal.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return safeOriginal;
                    return prefix + safeOriginal;
                }

                case AssetNamingMode.AvatarNamePrefix:
                {
                    if (string.IsNullOrEmpty(safeAvatar)) return safeOriginal;
                    string prefix = safeAvatar + "_";
                    if (avoidDuplicatePrefix && safeOriginal.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return safeOriginal;
                    return prefix + safeOriginal;
                }

                case AssetNamingMode.Custom:
                {
                    string fmt = string.IsNullOrWhiteSpace(customNameFormat) ? "{name}" : customNameFormat;

                    // 先頭がプレフィックス形式で重複回避が有効な場合をチェック
                    if (avoidDuplicatePrefix)
                    {
                        int nameIdx = fmt.IndexOf("{name}", StringComparison.Ordinal);
                        if (nameIdx > 0)
                        {
                            string resolvedPrefix = fmt.Substring(0, nameIdx)
                                .Replace("{avatar}", safeAvatar)
                                .Replace("{initial}", initial);
                            resolvedPrefix = SanitizeFileName(resolvedPrefix);
                            if (!string.IsNullOrEmpty(resolvedPrefix) &&
                                safeOriginal.StartsWith(resolvedPrefix, StringComparison.OrdinalIgnoreCase))
                            {
                                string resolvedSuffix = fmt.Substring(nameIdx + "{name}".Length)
                                    .Replace("{avatar}", safeAvatar)
                                    .Replace("{initial}", initial);
                                return SanitizeFileName(safeOriginal + resolvedSuffix);
                            }
                        }
                    }

                    string formatted = fmt
                        .Replace("{avatar}", safeAvatar)
                        .Replace("{initial}", initial)
                        .Replace("{name}", safeOriginal);

                    formatted = SanitizeFileName(formatted);
                    return string.IsNullOrEmpty(formatted) ? safeOriginal : formatted;
                }

                default:
                    return safeOriginal;
            }
        }

        /// <summary>
        /// フォルダ名として使うアイテム名を整形する。
        /// </summary>
        public string FormatFolderName(string avatarName, string originalName)
        {
            string safeOriginal = SanitizeFileName(originalName);
            if (string.IsNullOrEmpty(safeOriginal))
                safeOriginal = "Item";
            return applyNamingToFolder ? FormatAssetName(avatarName, safeOriginal) : safeOriginal;
        }

        /// <summary>
        /// Unity アセットパスをスラッシュ区切り・末尾スラッシュなしに正規化する。
        /// </summary>
        public static string NormalizeAssetPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string p = path.Trim().Replace('\\', '/');
            while (p.EndsWith("/"))
            {
                p = p.Substring(0, p.Length - 1);
            }
            return p;
        }

        /// <summary>
        /// 相対サブパス（例: "Outfits/Winter"）を安全なセグメントに正規化する。
        /// </summary>
        public static string NormalizeRelativeSubPath(string subPath)
        {
            if (string.IsNullOrWhiteSpace(subPath)) return "";
            string[] parts = subPath.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder();
            foreach (string part in parts)
            {
                string safe = SanitizeFileName(part);
                if (string.IsNullOrEmpty(safe) || safe == "." || safe == "..")
                    continue;
                if (sb.Length > 0) sb.Append('/');
                sb.Append(safe);
            }
            return sb.ToString();
        }

        /// <summary>
        /// ファイル名／フォルダ名に使えない文字を除去・置換する。
        /// </summary>
        public static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char c in name.Trim())
            {
                bool isInvalid = c == '/' || c == '\\' || c == ':';
                if (!isInvalid)
                {
                    for (int i = 0; i < invalid.Length; i++)
                    {
                        if (c == invalid[i])
                        {
                            isInvalid = true;
                            break;
                        }
                    }
                }
                sb.Append(isInvalid ? '_' : c);
            }
            return sb.ToString().Trim().TrimEnd('.');
        }
    }
}
