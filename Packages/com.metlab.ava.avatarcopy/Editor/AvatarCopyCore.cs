// v1.0.0
// 「アバター専用コピーをつくるやつ」のコア処理。
// ・Prefab（素体・衣装・髪・小物）の独立コピーとマテリアル（任意でテクスチャ・マテリアル切替アニメ）の自動複製＆差し替え
// ・シーン上のアバターをスキャンし、外部参照のままになっている Prefab／マテリアルを検出して一括専用化＆差し替え
// ・FBX モデル本体はコピーせず、元のメッシュ参照を維持してプロジェクト容量を抑える設計

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Metlab.AvatarCopy
{
    /// <summary>
    /// 1件のコピー／専用化処理の実行結果。
    /// </summary>
    public class CopyExecutionResult
    {
        public string sourceName;
        public bool succeeded;
        public string errorMessage;
        public string outputFolderPath;
        public string createdPrefabPath;
        public GameObject createdPrefabAsset;
        public GameObject instantiatedObject;
        public int copiedMaterialCount;
        public int skippedMaterialCount;
        public int copiedTextureCount;
        public int copiedAnimationCount;
        public readonly List<string> notes = new List<string>();
    }

    /// <summary>
    /// シーン上のアバターをスキャンして見つかった1つの対象エントリ。
    /// </summary>
    public class SceneScanEntry
    {
        public GameObject targetObject;
        public string displayName;
        public string folderName;
        public bool isAvatarRoot;
        public bool selected;

        // Prefab 状態
        public bool isPrefabInstance;
        public bool isPrefabShared;
        public bool canCreateIndependentPrefab;
        public string prefabBlockedReason;
        public string sourcePrefabPath;

        // マテリアル状態
        public readonly List<Material> sharedMaterials = new List<Material>();
        public readonly List<Material> dedicatedMaterials = new List<Material>();

        public bool NeedsAction => isPrefabShared || sharedMaterials.Count > 0;
    }

    /// <summary>
    /// コピー・差し替え・スキャンの実処理を提供する静的クラス。
    /// </summary>
    public static class AvatarCopyCore
    {
        // =============================================================
        //  アバターフォルダ管理
        // =============================================================

        /// <summary>
        /// 基準フォルダ配下のアバターフォルダ名一覧を取得する。
        /// </summary>
        public static List<string> GetAvatarFolderNames(string avatarRootPath)
        {
            var result = new List<string>();
            string normalizedRoot = AvatarCopySettings.NormalizeAssetPath(avatarRootPath);
            if (string.IsNullOrEmpty(normalizedRoot) || !AssetDatabase.IsValidFolder(normalizedRoot))
                return result;

            string[] subFolders = AssetDatabase.GetSubFolders(normalizedRoot);
            foreach (string folder in subFolders)
            {
                string name = Path.GetFileName(folder);
                if (!string.IsNullOrEmpty(name) && !name.StartsWith("."))
                {
                    result.Add(name);
                }
            }

            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        /// <summary>
        /// 指定パスまでのフォルダ階層を Assets 配下に再帰作成する。
        /// </summary>
        public static bool EnsureAssetFolderExists(string assetFolderPath)
        {
            string normalized = AvatarCopySettings.NormalizeAssetPath(assetFolderPath);
            if (string.IsNullOrEmpty(normalized))
                return false;

            if (!normalized.Equals("Assets", StringComparison.OrdinalIgnoreCase) &&
                !normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (AssetDatabase.IsValidFolder(normalized))
                return true;

            string[] parts = normalized.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    string guid = AssetDatabase.CreateFolder(current, parts[i]);
                    if (string.IsNullOrEmpty(guid))
                        return false;
                }
                current = next;
            }

            return AssetDatabase.IsValidFolder(normalized);
        }

        /// <summary>
        /// アセットパスが指定アバターフォルダ配下にあるか判定する。
        /// </summary>
        public static bool IsPathInsideFolder(string assetPath, string folderPath)
        {
            string p = AvatarCopySettings.NormalizeAssetPath(assetPath);
            string f = AvatarCopySettings.NormalizeAssetPath(folderPath);
            if (string.IsNullOrEmpty(p) || string.IsNullOrEmpty(f))
                return false;

            if (p.Equals(f, StringComparison.OrdinalIgnoreCase))
                return true;

            return p.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Unity 組み込みリソースなどコピー対象外のパスかどうか判定する。
        /// </summary>
        public static bool IsBuiltinOrInvalidAssetPath(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return true;

            string p = assetPath.Replace('\\', '/');
            if (p.StartsWith("Resources/", StringComparison.OrdinalIgnoreCase))
                return true;
            if (p.StartsWith("Library/", StringComparison.OrdinalIgnoreCase))
                return true;
            if (!p.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
                !p.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        /// <summary>
        /// VRCAvatarDescriptor（型名ベースで判定し、SDK未導入環境でも安全に動作）を探す。
        /// </summary>
        public static GameObject FindAvatarRootFromSelection(GameObject selected)
        {
            if (selected == null) return null;

            Transform cur = selected.transform;
            while (cur != null)
            {
                if (HasAvatarDescriptor(cur.gameObject))
                    return cur.gameObject;
                cur = cur.parent;
            }

            // シーンルートのオブジェクトを返す
            return selected.transform.root.gameObject;
        }

        /// <summary>
        /// 指定 GameObject が VRCAvatarDescriptor を持っているか判定する。
        /// </summary>
        public static bool HasAvatarDescriptor(GameObject go)
        {
            if (go == null) return false;
            var comps = go.GetComponents<Component>();
            for (int i = 0; i < comps.Length; i++)
            {
                if (comps[i] != null && comps[i].GetType().Name == "VRCAvatarDescriptor")
                    return true;
            }
            return false;
        }

        // =============================================================
        //  モードA: Prefab アセットからの専用コピー
        // =============================================================

        /// <summary>
        /// Project 内の Prefab（または FBX モデル）をアバター専用に完全コピーする。
        /// </summary>
        public static CopyExecutionResult CopyPrefabAssetForAvatar(
            GameObject sourcePrefab,
            string avatarName,
            AvatarCopySettings settings,
            string customFolderName = null,
            bool forceDirectUnderAvatar = false,
            bool instantiateToScene = false,
            Transform sceneParent = null)
        {
            var result = new CopyExecutionResult
            {
                sourceName = sourcePrefab != null ? sourcePrefab.name : "(なし)"
            };

            if (sourcePrefab == null)
            {
                result.errorMessage = "元の Prefab が指定されていません。";
                return result;
            }

            string avatarFolder = settings.GetAvatarFolderPath(avatarName);
            if (string.IsNullOrEmpty(avatarFolder))
            {
                result.errorMessage = "対象アバター名または保存先ベースフォルダが未設定です。";
                return result;
            }

            if (!EnsureAssetFolderExists(avatarFolder))
            {
                result.errorMessage = $"アバターフォルダを作成できませんでした: {avatarFolder}";
                return result;
            }

            string itemParentFolder = settings.GetItemParentFolderPath(avatarName, forceDirectUnderAvatar);
            if (!EnsureAssetFolderExists(itemParentFolder))
            {
                result.errorMessage = $"保存先フォルダを作成できませんでした: {itemParentFolder}";
                return result;
            }

            string rawFolderName = string.IsNullOrWhiteSpace(customFolderName)
                ? settings.FormatFolderName(avatarName, sourcePrefab.name)
                : AvatarCopySettings.SanitizeFileName(customFolderName);

            if (string.IsNullOrEmpty(rawFolderName))
                rawFolderName = "Item";

            string itemFolder = GetUniqueFolderPath(itemParentFolder, rawFolderName);
            if (!EnsureAssetFolderExists(itemFolder))
            {
                result.errorMessage = $"アイテム用フォルダを作成できませんでした: {itemFolder}";
                return result;
            }
            result.outputFolderPath = itemFolder;

            GameObject tempInstance = null;
            try
            {
                // 作業用に一時インスタンス化（シーン上には最終的に残さない）
                UnityEngine.Object instantiated = PrefabUtility.InstantiatePrefab(sourcePrefab);
                tempInstance = instantiated as GameObject;
                if (tempInstance == null)
                {
                    tempInstance = UnityEngine.Object.Instantiate(sourcePrefab);
                    tempInstance.name = sourcePrefab.name;
                }

                // 元の Prefab との接続を完全に解除し、完全に独立したコピーにする
                // （FBX メッシュへの参照はそのまま維持されるため容量は増えない）
                if (PrefabUtility.IsPartOfPrefabInstance(tempInstance))
                {
                    PrefabUtility.UnpackPrefabInstance(
                        tempInstance,
                        PrefabUnpackMode.Completely,
                        InteractionMode.AutomatedAction);
                }

                // マテリアル（＋任意でテクスチャ・マテリアル切替アニメ）を複製して参照差し替え
                DuplicateAndRemapAssetsOnHierarchy(
                    tempInstance,
                    avatarName,
                    avatarFolder,
                    itemFolder,
                    settings,
                    result,
                    recordUndo: false);

                // 専用 Prefab として保存
                string formattedPrefabName = settings.FormatAssetName(avatarName, sourcePrefab.name);
                tempInstance.name = formattedPrefabName;

                string prefabDstPath = AssetDatabase.GenerateUniqueAssetPath($"{itemFolder}/{formattedPrefabName}.prefab");
                GameObject savedPrefab = PrefabUtility.SaveAsPrefabAsset(tempInstance, prefabDstPath, out bool saveOk);
                if (!saveOk || savedPrefab == null)
                {
                    result.errorMessage = $"Prefab の保存に失敗しました: {prefabDstPath}";
                    return result;
                }

                result.createdPrefabPath = prefabDstPath;
                result.createdPrefabAsset = savedPrefab;
                result.succeeded = true;

                // 必要ならシーンへ自動配置
                if (instantiateToScene)
                {
                    GameObject placed = PrefabUtility.InstantiatePrefab(savedPrefab) as GameObject;
                    if (placed != null)
                    {
                        if (sceneParent != null)
                        {
                            placed.transform.SetParent(sceneParent, false);
                        }
                        Undo.RegisterCreatedObjectUndo(placed, "専用コピーPrefabをシーンへ配置");
                        result.instantiatedObject = placed;
                    }
                }
            }
            catch (Exception ex)
            {
                result.succeeded = false;
                result.errorMessage = $"コピー中にエラーが発生しました: {ex.Message}";
                Debug.LogException(ex);
            }
            finally
            {
                if (tempInstance != null)
                {
                    UnityEngine.Object.DestroyImmediate(tempInstance);
                }
            }

            AssetDatabase.SaveAssets();
            return result;
        }

        /// <summary>
        /// Prefab アセットが参照している外部（共有）マテリアルの件数を簡易調査する（UI表示用）。
        /// </summary>
        public static int CountExternalMaterialsInPrefab(GameObject prefabAsset, string avatarFolder)
        {
            if (prefabAsset == null) return 0;

            var mats = CollectMaterialsFromHierarchy(prefabAsset);
            int count = 0;
            foreach (Material mat in mats)
            {
                string path = AssetDatabase.GetAssetPath(mat);
                if (IsBuiltinOrInvalidAssetPath(path)) continue;
                if (!string.IsNullOrEmpty(avatarFolder) && IsPathInsideFolder(path, avatarFolder)) continue;
                count++;
            }
            return count;
        }

        // =============================================================
        //  モードB: シーン上のアバターをスキャン＆後から専用化
        // =============================================================

        /// <summary>
        /// シーン上のアバター階層をスキャンし、共有Prefab・共有マテリアルを使っている単位を抽出する。
        /// </summary>
        public static List<SceneScanEntry> ScanAvatarInScene(
            GameObject avatarRoot,
            string avatarName,
            AvatarCopySettings settings)
        {
            var entries = new List<SceneScanEntry>();
            if (avatarRoot == null) return entries;

            string avatarFolder = settings.GetAvatarFolderPath(avatarName);

            // 1. アバター直下〜子孫にある独立Prefabルート（衣装・髪・小物など）を収集
            var handledObjects = new HashSet<GameObject>();
            var candidateTargets = new List<GameObject>();

            // まずアバター直下の子を走査して、独立した衣装Prefabインスタンスやマテリアルを持つグループを拾う
            CollectSceneGroups(avatarRoot, avatarRoot, candidateTargets);

            // 先頭にアバター本体（直下の共有パーツ・素体メッシュ用）を評価
            var rootEntry = BuildSceneScanEntry(avatarRoot, isAvatarRoot: true, avatarFolder, settings, candidateTargets);
            entries.Add(rootEntry);

            // 子グループ（衣装・髪・小物など）を評価
            foreach (GameObject childTarget in candidateTargets)
            {
                if (childTarget == null || childTarget == avatarRoot || !handledObjects.Add(childTarget))
                    continue;

                var entry = BuildSceneScanEntry(childTarget, isAvatarRoot: false, avatarFolder, settings, null);
                // マテリアルもPrefabも全く関係ない空オブジェクトやArmatureは除外
                if (entry.isPrefabInstance || entry.sharedMaterials.Count > 0 || entry.dedicatedMaterials.Count > 0)
                {
                    entries.Add(entry);
                }
            }

            return entries;
        }

        private static void CollectSceneGroups(GameObject avatarRoot, GameObject current, List<GameObject> results)
        {
            Transform tr = current.transform;
            for (int i = 0; i < tr.childCount; i++)
            {
                GameObject child = tr.GetChild(i).gameObject;

                // 衣装や髪などの「Prefabインスタンスのルート」を見つけたらそれを1グループとする
                if (PrefabUtility.IsAnyPrefabInstanceRoot(child))
                {
                    results.Add(child);
                    continue;
                }

                // アバター直下の非Prefabオブジェクトの扱い
                if (current == avatarRoot)
                {
                    // 子孫に独立Prefabがある場合はさらに潜って拾う（例: Armature配下のアクセサリPrefab）
                    if (HasNestedPrefabRoot(child))
                    {
                        CollectSceneGroups(avatarRoot, child, results);
                    }
                    else if (IsLikelyUnpackedOutfitContainer(child))
                    {
                        // Unpack 済みの衣装フォルダ等も個別グループとして扱う
                        results.Add(child);
                    }
                }
                else
                {
                    CollectSceneGroups(avatarRoot, child, results);
                }
            }
        }

        private static bool IsLikelyUnpackedOutfitContainer(GameObject go)
        {
            if (go == null) return false;

            // Armature やボーンルートは衣装コンテナではない
            string lower = go.name.ToLowerInvariant();
            if (lower == "armature" || lower == "hips" || lower == "root")
                return false;

            // 自身に直接 Renderer が付いている単体メッシュ（Body, Face等）は素体本体側にまとめる
            if (go.GetComponent<Renderer>() != null)
                return false;

            // 自身に子があり、子孫に Renderer を持つなら Unpack 済み衣装／小物グループとみなす
            return go.GetComponentInChildren<Renderer>(true) != null;
        }

        private static bool HasNestedPrefabRoot(GameObject go)
        {
            Transform tr = go.transform;
            for (int i = 0; i < tr.childCount; i++)
            {
                GameObject child = tr.GetChild(i).gameObject;
                if (PrefabUtility.IsAnyPrefabInstanceRoot(child) || HasNestedPrefabRoot(child))
                    return true;
            }
            return false;
        }

        private static SceneScanEntry BuildSceneScanEntry(
            GameObject target,
            bool isAvatarRoot,
            string avatarFolder,
            AvatarCopySettings settings,
            List<GameObject> excludedChildGroups)
        {
            var entry = new SceneScanEntry
            {
                targetObject = target,
                displayName = isAvatarRoot ? $"{target.name}（アバター本体）" : target.name,
                folderName = AvatarCopySettings.SanitizeFileName(target.name),
                isAvatarRoot = isAvatarRoot,
            };

            // Prefab 状態チェック
            entry.isPrefabInstance = PrefabUtility.IsPartOfPrefabInstance(target);
            if (entry.isPrefabInstance)
            {
                GameObject source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(target);
                if (source == null)
                    source = PrefabUtility.GetCorrespondingObjectFromSource(target);

                if (source != null)
                {
                    entry.sourcePrefabPath = AssetDatabase.GetAssetPath(source);
                    if (!IsBuiltinOrInvalidAssetPath(entry.sourcePrefabPath))
                    {
                        entry.isPrefabShared = string.IsNullOrEmpty(avatarFolder) ||
                                               !IsPathInsideFolder(entry.sourcePrefabPath, avatarFolder);
                    }
                }
            }

            // 独立した専用Prefabとして保存可能かチェック
            CheckCanCreateIndependentPrefab(target, isAvatarRoot, out bool canCreate, out string reason);
            entry.canCreateIndependentPrefab = canCreate;
            entry.prefabBlockedReason = reason;

            // マテリアル収集（アバター本体の場合は、子衣装グループ配下のマテリアルを二重計上しない）
            var excludedSet = excludedChildGroups != null ? new HashSet<GameObject>(excludedChildGroups) : null;
            var mats = CollectMaterialsFromHierarchy(target, excludedSet);

            foreach (Material mat in mats)
            {
                string path = AssetDatabase.GetAssetPath(mat);
                if (IsBuiltinOrInvalidAssetPath(path)) continue;

                if (!string.IsNullOrEmpty(avatarFolder) && IsPathInsideFolder(path, avatarFolder))
                    entry.dedicatedMaterials.Add(mat);
                else
                    entry.sharedMaterials.Add(mat);
            }

            entry.selected = entry.NeedsAction;
            return entry;
        }

        private static void CheckCanCreateIndependentPrefab(
            GameObject target,
            bool isAvatarRoot,
            out bool canCreate,
            out string reason)
        {
            if (target == null)
            {
                canCreate = false;
                reason = "対象が見つかりません。";
                return;
            }

            if (!PrefabUtility.IsPartOfPrefabInstance(target))
            {
                // もともと Prefab ではない（すでに Unpack 済みなど）→ 新規 Prefab 保存可能
                canCreate = true;
                reason = "";
                return;
            }

            if (isAvatarRoot)
            {
                // ルートが最外 Prefab インスタンスなら OutermostRoot で安全に切離し可能
                GameObject outermost = PrefabUtility.GetOutermostPrefabInstanceRoot(target);
                if (outermost == target)
                {
                    canCreate = true;
                    reason = "";
                }
                else
                {
                    canCreate = false;
                    reason = "親オブジェクトが Prefab インスタンスのため、マテリアルのみ専用化します。";
                }
                return;
            }

            // 子オブジェクト（衣装など）の場合：
            // 最外 Prefab ルートであるか、親 Prefab に後から追加された Override オブジェクトなら独立化可能
            GameObject outer = PrefabUtility.GetOutermostPrefabInstanceRoot(target);
            if (outer == target || PrefabUtility.IsAddedGameObjectOverride(target))
            {
                canCreate = true;
                reason = "";
            }
            else
            {
                canCreate = false;
                reason = "親Prefab内部のパーツのため単独Prefab化できません（マテリアルのみ専用化します）。";
            }
        }

        /// <summary>
        /// シーン上の対象オブジェクトをアバター専用化する（マテリアル複製＆差し替え、任意で専用Prefab保存＆接続）。
        /// </summary>
        public static CopyExecutionResult IsolateSceneEntry(
            SceneScanEntry entry,
            string avatarName,
            AvatarCopySettings settings,
            bool createDedicatedPrefab,
            List<GameObject> excludedChildGroupsForRoot = null)
        {
            var result = new CopyExecutionResult
            {
                sourceName = entry != null ? entry.displayName : "(なし)"
            };

            if (entry == null || entry.targetObject == null)
            {
                result.errorMessage = "対象オブジェクトが見つかりません。";
                return result;
            }

            string avatarFolder = settings.GetAvatarFolderPath(avatarName);
            if (string.IsNullOrEmpty(avatarFolder))
            {
                result.errorMessage = "対象アバター名または保存先ベースフォルダが未設定です。";
                return result;
            }

            if (!EnsureAssetFolderExists(avatarFolder))
            {
                result.errorMessage = $"アバターフォルダを作成できませんでした: {avatarFolder}";
                return result;
            }

            // アバター本体はアバターフォルダ直下に、衣装等はサブフォルダ配下に保存
            bool forceDirect = entry.isAvatarRoot || settings.saveDirectlyUnderAvatarFolder;
            string itemParentFolder = settings.GetItemParentFolderPath(avatarName, forceDirect);
            if (!EnsureAssetFolderExists(itemParentFolder))
            {
                result.errorMessage = $"保存先フォルダを作成できませんでした: {itemParentFolder}";
                return result;
            }

            string folderName = string.IsNullOrWhiteSpace(entry.folderName)
                ? settings.FormatFolderName(avatarName, entry.targetObject.name)
                : AvatarCopySettings.SanitizeFileName(entry.folderName);

            // アバター本体でフォルダ名がアバター名と同じならアバターフォルダ直下をそのまま使う
            string itemFolder;
            if (entry.isAvatarRoot &&
                folderName.Equals(avatarName, StringComparison.OrdinalIgnoreCase))
            {
                itemFolder = avatarFolder;
            }
            else
            {
                itemFolder = $"{itemParentFolder}/{folderName}";
                if (!EnsureAssetFolderExists(itemFolder))
                {
                    result.errorMessage = $"出力先フォルダを作成できませんでした: {itemFolder}";
                    return result;
                }
            }
            result.outputFolderPath = itemFolder;

            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName($"アバター専用化: {entry.targetObject.name}");

            try
            {
                GameObject target = entry.targetObject;

                // 1. 共有マテリアル（＋任意でテクスチャ・アニメ）を複製してシーン上の参照を差し替え
                var excludedSet = (entry.isAvatarRoot && excludedChildGroupsForRoot != null)
                    ? new HashSet<GameObject>(excludedChildGroupsForRoot)
                    : null;

                DuplicateAndRemapAssetsOnHierarchy(
                    target,
                    avatarName,
                    avatarFolder,
                    itemFolder,
                    settings,
                    result,
                    recordUndo: true,
                    excludedChildRoots: excludedSet);

                // 2. 専用 Prefab 化（設定ON かつ 可能な場合）
                if (createDedicatedPrefab)
                {
                    CheckCanCreateIndependentPrefab(target, entry.isAvatarRoot, out bool canCreate, out string blockedReason);
                    if (!canCreate)
                    {
                        result.notes.Add(blockedReason);
                    }
                    else
                    {
                        // 既にアバターフォルダ配下の専用 Prefab に接続済みなら再保存せず維持
                        bool alreadyDedicatedPrefab = entry.isPrefabInstance && !entry.isPrefabShared;
                        if (alreadyDedicatedPrefab)
                        {
                            result.notes.Add("Prefab はすでにこのアバター専用フォルダ内にあるため維持しました。");
                        }
                        else
                        {
                            // 元の共有 Prefab との接続を切る
                            if (PrefabUtility.IsPartOfPrefabInstance(target))
                            {
                                // アバター本体は子衣装のPrefab接続を壊さないよう OutermostRoot のみ解除
                                // 衣装単体は完全独立にするため Completely で解除
                                PrefabUnpackMode unpackMode = entry.isAvatarRoot
                                    ? PrefabUnpackMode.OutermostRoot
                                    : PrefabUnpackMode.Completely;

                                PrefabUtility.UnpackPrefabInstance(target, unpackMode, InteractionMode.UserAction);
                            }

                            string formattedPrefabName = settings.FormatAssetName(avatarName, target.name);
                            string prefabDstPath = AssetDatabase.GenerateUniqueAssetPath($"{itemFolder}/{formattedPrefabName}.prefab");

                            GameObject saved = PrefabUtility.SaveAsPrefabAssetAndConnect(
                                target,
                                prefabDstPath,
                                InteractionMode.UserAction,
                                out bool saveOk);

                            if (saveOk && saved != null)
                            {
                                result.createdPrefabPath = prefabDstPath;
                                result.createdPrefabAsset = saved;
                            }
                            else
                            {
                                result.notes.Add("専用 Prefab の保存をスキップしました（マテリアル差し替えは完了しています）。");
                            }
                        }
                    }
                }

                result.succeeded = true;
            }
            catch (Exception ex)
            {
                result.succeeded = false;
                result.errorMessage = $"専用化中にエラーが発生しました: {ex.Message}";
                Debug.LogException(ex);
            }
            finally
            {
                Undo.CollapseUndoOperations(undoGroup);
            }

            AssetDatabase.SaveAssets();
            return result;
        }

        // =============================================================
        //  内部共通：マテリアル・テクスチャ・アニメの複製と参照差し替え
        // =============================================================

        private static void DuplicateAndRemapAssetsOnHierarchy(
            GameObject root,
            string avatarName,
            string avatarFolder,
            string itemFolder,
            AvatarCopySettings settings,
            CopyExecutionResult result,
            bool recordUndo,
            HashSet<GameObject> excludedChildRoots = null)
        {
            string matFolder = settings.createMaterialsSubFolder
                ? $"{itemFolder}/Materials"
                : itemFolder;
            string texFolder = $"{itemFolder}/Textures";
            string animFolder = $"{itemFolder}/Animations";

            var materialMap = new Dictionary<Material, Material>();
            var textureMap = new Dictionary<Texture, Texture>();

            // 1. 階層内の全マテリアルを収集
            var allMaterials = CollectMaterialsFromHierarchy(root, excludedChildRoots);

            foreach (Material srcMat in allMaterials)
            {
                if (srcMat == null) continue;
                string srcPath = AssetDatabase.GetAssetPath(srcMat);

                if (IsBuiltinOrInvalidAssetPath(srcPath))
                {
                    result.skippedMaterialCount++;
                    continue;
                }

                if (settings.skipAssetsAlreadyInAvatarFolder && IsPathInsideFolder(srcPath, avatarFolder))
                {
                    result.skippedMaterialCount++;
                    continue;
                }

                if (materialMap.ContainsKey(srcMat))
                    continue;

                if (!EnsureAssetFolderExists(matFolder))
                    throw new IOException($"マテリアル保存フォルダを作成できませんでした: {matFolder}");

                Material copiedMat = DuplicateSingleMaterial(srcMat, srcPath, matFolder, avatarName, settings);
                if (copiedMat != null)
                {
                    materialMap[srcMat] = copiedMat;
                    result.copiedMaterialCount++;

                    // オプション：テクスチャも一緒にコピーして新マテリアルへ差し替え
                    if (settings.copyTextures)
                    {
                        int texCount = DuplicateTexturesForMaterial(
                            copiedMat,
                            avatarName,
                            avatarFolder,
                            texFolder,
                            settings,
                            textureMap);
                        result.copiedTextureCount += texCount;
                    }
                }
            }

            // 2. Renderer の sharedMaterials を差し替え
            if (materialMap.Count > 0)
            {
                RemapRenderersInHierarchy(root, materialMap, recordUndo, excludedChildRoots);
                RemapComponentMaterialReferencesInHierarchy(root, materialMap, recordUndo, excludedChildRoots);
            }

            // 3. オプション：マテリアル切替を含むアニメーション（.anim / .controller）も複製＆差し替え
            if (settings.copyMaterialAnimations && materialMap.Count > 0)
            {
                int animCount = DuplicateAndRemapMaterialAnimations(
                    root,
                    materialMap,
                    avatarName,
                    avatarFolder,
                    animFolder,
                    settings,
                    recordUndo,
                    excludedChildRoots);
                result.copiedAnimationCount += animCount;
            }
        }

        /// <summary>
        /// 単一マテリアルを複製する（通常の .mat ファイルと FBX 内サブアセットの両方に対応）。
        /// </summary>
        private static Material DuplicateSingleMaterial(
            Material srcMat,
            string srcPath,
            string matFolder,
            string avatarName,
            AvatarCopySettings settings)
        {
            string formattedName = settings.FormatAssetName(avatarName, srcMat.name);
            string dstPath = AssetDatabase.GenerateUniqueAssetPath($"{matFolder}/{formattedName}.mat");

            bool isSubAsset = AssetDatabase.IsSubAsset(srcMat) ||
                              !srcPath.EndsWith(".mat", StringComparison.OrdinalIgnoreCase);

            if (isSubAsset)
            {
                // FBX 埋め込みマテリアルなどは新規 Material アセットとして抽出保存
                Material newMat = new Material(srcMat)
                {
                    name = Path.GetFileNameWithoutExtension(dstPath)
                };
                AssetDatabase.CreateAsset(newMat, dstPath);
                return AssetDatabase.LoadAssetAtPath<Material>(dstPath);
            }
            else
            {
                if (!AssetDatabase.CopyAsset(srcPath, dstPath))
                {
                    Debug.LogWarning($"[アバター専用コピー] マテリアルのコピーに失敗しました: {srcPath} -> {dstPath}");
                    return null;
                }

                Material loaded = AssetDatabase.LoadAssetAtPath<Material>(dstPath);
                if (loaded == null)
                {
                    AssetDatabase.ImportAsset(dstPath, ImportAssetOptions.ForceSynchronousImport);
                    loaded = AssetDatabase.LoadAssetAtPath<Material>(dstPath);
                }
                return loaded;
            }
        }

        /// <summary>
        /// 複製したマテリアル内の全テクスチャ参照を走査し、必要なら複製して差し替える。
        /// </summary>
        private static int DuplicateTexturesForMaterial(
            Material targetMat,
            string avatarName,
            string avatarFolder,
            string texFolder,
            AvatarCopySettings settings,
            Dictionary<Texture, Texture> textureMap)
        {
            int newlyCopied = 0;
            var so = new SerializedObject(targetMat);
            SerializedProperty texEnvs = so.FindProperty("m_SavedProperties.m_TexEnvs");
            if (texEnvs == null || !texEnvs.isArray)
                return 0;

            bool modified = false;
            for (int i = 0; i < texEnvs.arraySize; i++)
            {
                SerializedProperty elem = texEnvs.GetArrayElementAtIndex(i);
                SerializedProperty texProp = elem.FindPropertyRelative("second.m_Texture");
                if (texProp == null) continue;

                Texture srcTex = texProp.objectReferenceValue as Texture;
                if (srcTex == null) continue;

                string srcPath = AssetDatabase.GetAssetPath(srcTex);
                if (IsBuiltinOrInvalidAssetPath(srcPath)) continue;
                if (settings.skipAssetsAlreadyInAvatarFolder && IsPathInsideFolder(srcPath, avatarFolder)) continue;

                if (!textureMap.TryGetValue(srcTex, out Texture dstTex))
                {
                    if (!EnsureAssetFolderExists(texFolder))
                        continue;

                    string ext = Path.GetExtension(srcPath);
                    if (string.IsNullOrEmpty(ext)) continue;

                    string formattedName = settings.FormatAssetName(avatarName, Path.GetFileNameWithoutExtension(srcPath));
                    string dstPath = AssetDatabase.GenerateUniqueAssetPath($"{texFolder}/{formattedName}{ext}");

                    if (AssetDatabase.CopyAsset(srcPath, dstPath))
                    {
                        dstTex = AssetDatabase.LoadAssetAtPath<Texture>(dstPath);
                        if (dstTex == null)
                        {
                            AssetDatabase.ImportAsset(dstPath, ImportAssetOptions.ForceSynchronousImport);
                            dstTex = AssetDatabase.LoadAssetAtPath<Texture>(dstPath);
                        }
                        if (dstTex != null)
                        {
                            textureMap[srcTex] = dstTex;
                            newlyCopied++;
                        }
                    }
                }

                if (dstTex != null && dstTex != srcTex)
                {
                    texProp.objectReferenceValue = dstTex;
                    modified = true;
                }
            }

            if (modified)
            {
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(targetMat);
            }

            return newlyCopied;
        }

        /// <summary>
        /// 階層内の全 Renderer およびコンポーネントから参照されているマテリアルを収集する。
        /// </summary>
        public static HashSet<Material> CollectMaterialsFromHierarchy(
            GameObject root,
            HashSet<GameObject> excludedChildRoots = null)
        {
            var result = new HashSet<Material>();
            if (root == null) return result;

            TraverseHierarchy(root, excludedChildRoots, go =>
            {
                // Renderer の sharedMaterials
                var renderers = go.GetComponents<Renderer>();
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer r = renderers[i];
                    if (r == null) continue;
                    Material[] mats = r.sharedMaterials;
                    if (mats == null) continue;
                    for (int m = 0; m < mats.Length; m++)
                    {
                        if (mats[m] != null) result.Add(mats[m]);
                    }
                }

                // その他コンポーネント（MA やカスタムスクリプト等）の Material 参照
                var comps = go.GetComponents<Component>();
                for (int i = 0; i < comps.Length; i++)
                {
                    Component c = comps[i];
                    if (c == null || c is Transform || c is Renderer) continue;

                    CollectMaterialRefsFromComponent(c, result);
                }
            });

            return result;
        }

        private static void CollectMaterialRefsFromComponent(Component comp, HashSet<Material> result)
        {
            try
            {
                var so = new SerializedObject(comp);
                SerializedProperty prop = so.GetIterator();
                bool enterChildren = true;
                int guard = 0;
                while (prop.Next(enterChildren) && guard++ < 2000)
                {
                    enterChildren = prop.propertyType != SerializedPropertyType.String &&
                                    prop.propertyType != SerializedPropertyType.ObjectReference;

                    if (prop.propertyType == SerializedPropertyType.ObjectReference &&
                        prop.objectReferenceValue is Material mat &&
                        mat != null)
                    {
                        result.Add(mat);
                    }
                }
            }
            catch
            {
                // 特殊なコンポーネントで SerializedObject 走査できない場合はスキップ
            }
        }

        private static void RemapRenderersInHierarchy(
            GameObject root,
            Dictionary<Material, Material> materialMap,
            bool recordUndo,
            HashSet<GameObject> excludedChildRoots)
        {
            TraverseHierarchy(root, excludedChildRoots, go =>
            {
                var renderers = go.GetComponents<Renderer>();
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer r = renderers[i];
                    if (r == null) continue;
                    Material[] mats = r.sharedMaterials;
                    if (mats == null || mats.Length == 0) continue;

                    bool changed = false;
                    for (int m = 0; m < mats.Length; m++)
                    {
                        if (mats[m] != null && materialMap.TryGetValue(mats[m], out Material newMat))
                        {
                            mats[m] = newMat;
                            changed = true;
                        }
                    }

                    if (changed)
                    {
                        if (recordUndo) Undo.RecordObject(r, "専用マテリアルへ差し替え");
                        r.sharedMaterials = mats;
                        EditorUtility.SetDirty(r);
                    }
                }
            });
        }

        private static void RemapComponentMaterialReferencesInHierarchy(
            GameObject root,
            Dictionary<Material, Material> materialMap,
            bool recordUndo,
            HashSet<GameObject> excludedChildRoots)
        {
            TraverseHierarchy(root, excludedChildRoots, go =>
            {
                var comps = go.GetComponents<Component>();
                for (int i = 0; i < comps.Length; i++)
                {
                    Component c = comps[i];
                    if (c == null || c is Transform || c is Renderer) continue;

                    try
                    {
                        var so = new SerializedObject(c);
                        SerializedProperty prop = so.GetIterator();
                        bool enterChildren = true;
                        bool changed = false;
                        int guard = 0;

                        while (prop.Next(enterChildren) && guard++ < 2000)
                        {
                            enterChildren = prop.propertyType != SerializedPropertyType.String &&
                                            prop.propertyType != SerializedPropertyType.ObjectReference;

                            if (prop.propertyType == SerializedPropertyType.ObjectReference &&
                                prop.objectReferenceValue is Material mat &&
                                mat != null &&
                                materialMap.TryGetValue(mat, out Material newMat))
                            {
                                prop.objectReferenceValue = newMat;
                                changed = true;
                            }
                        }

                        if (changed)
                        {
                            if (recordUndo) so.ApplyModifiedProperties();
                            else so.ApplyModifiedPropertiesWithoutUndo();
                            EditorUtility.SetDirty(c);
                        }
                    }
                    catch
                    {
                        // スキップ
                    }
                }
            });
        }

        /// <summary>
        /// 階層内のコンポーネントが参照する AnimatorController / AnimationClip のうち、
        /// マテリアル切替を含むものを複製し、新しい専用マテリアルへ差し替える。
        /// </summary>
        private static int DuplicateAndRemapMaterialAnimations(
            GameObject root,
            Dictionary<Material, Material> materialMap,
            string avatarName,
            string avatarFolder,
            string animFolder,
            AvatarCopySettings settings,
            bool recordUndo,
            HashSet<GameObject> excludedChildRoots)
        {
            int copiedCount = 0;
            var clipMap = new Dictionary<AnimationClip, AnimationClip>();
            var controllerMap = new Dictionary<AnimatorController, AnimatorController>();

            TraverseHierarchy(root, excludedChildRoots, go =>
            {
                var comps = go.GetComponents<Component>();
                for (int i = 0; i < comps.Length; i++)
                {
                    Component c = comps[i];
                    if (c == null || c is Transform || c is Renderer) continue;

                    try
                    {
                        var so = new SerializedObject(c);
                        SerializedProperty prop = so.GetIterator();
                        bool enterChildren = true;
                        bool changed = false;
                        int guard = 0;

                        while (prop.Next(enterChildren) && guard++ < 2000)
                        {
                            enterChildren = prop.propertyType != SerializedPropertyType.String &&
                                            prop.propertyType != SerializedPropertyType.ObjectReference;

                            if (prop.propertyType != SerializedPropertyType.ObjectReference ||
                                prop.objectReferenceValue == null)
                                continue;

                            if (prop.objectReferenceValue is AnimationClip clip)
                            {
                                AnimationClip newClip = TryDuplicateClipIfUsesMappedMaterial(
                                    clip, materialMap, avatarName, avatarFolder, animFolder, settings, clipMap, ref copiedCount);
                                if (newClip != null && newClip != clip)
                                {
                                    prop.objectReferenceValue = newClip;
                                    changed = true;
                                }
                            }
                            else if (prop.objectReferenceValue is AnimatorController ctrl)
                            {
                                AnimatorController newCtrl = TryDuplicateControllerIfUsesMappedMaterial(
                                    ctrl, materialMap, avatarName, avatarFolder, animFolder, settings, clipMap, controllerMap, ref copiedCount);
                                if (newCtrl != null && newCtrl != ctrl)
                                {
                                    prop.objectReferenceValue = newCtrl;
                                    changed = true;
                                }
                            }
                        }

                        if (changed)
                        {
                            if (recordUndo) so.ApplyModifiedProperties();
                            else so.ApplyModifiedPropertiesWithoutUndo();
                            EditorUtility.SetDirty(c);
                        }
                    }
                    catch
                    {
                        // スキップ
                    }
                }
            });

            return copiedCount;
        }

        private static bool ClipUsesAnyMappedMaterial(AnimationClip clip, Dictionary<Material, Material> materialMap)
        {
            if (clip == null) return false;
            var bindings = AnimationUtility.GetObjectReferenceCurveBindings(clip);
            for (int i = 0; i < bindings.Length; i++)
            {
                if (bindings[i].type == null || !typeof(Renderer).IsAssignableFrom(bindings[i].type))
                    continue;

                var keys = AnimationUtility.GetObjectReferenceCurve(clip, bindings[i]);
                if (keys == null) continue;
                for (int k = 0; k < keys.Length; k++)
                {
                    if (keys[k].value is Material m && materialMap.ContainsKey(m))
                        return true;
                }
            }
            return false;
        }

        private static AnimationClip TryDuplicateClipIfUsesMappedMaterial(
            AnimationClip srcClip,
            Dictionary<Material, Material> materialMap,
            string avatarName,
            string avatarFolder,
            string animFolder,
            AvatarCopySettings settings,
            Dictionary<AnimationClip, AnimationClip> clipMap,
            ref int copiedCount)
        {
            if (srcClip == null) return null;
            if (clipMap.TryGetValue(srcClip, out AnimationClip existing))
                return existing;

            if (!ClipUsesAnyMappedMaterial(srcClip, materialMap))
                return null;

            string srcPath = AssetDatabase.GetAssetPath(srcClip);
            if (IsBuiltinOrInvalidAssetPath(srcPath))
                return null;

            AnimationClip targetClip;
            if (settings.skipAssetsAlreadyInAvatarFolder && IsPathInsideFolder(srcPath, avatarFolder))
            {
                targetClip = srcClip;
            }
            else
            {
                if (!EnsureAssetFolderExists(animFolder))
                    return null;

                string formattedName = settings.FormatAssetName(avatarName, srcClip.name);
                string dstPath = AssetDatabase.GenerateUniqueAssetPath($"{animFolder}/{formattedName}.anim");
                if (!AssetDatabase.CopyAsset(srcPath, dstPath))
                    return null;

                targetClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(dstPath);
                if (targetClip == null)
                {
                    AssetDatabase.ImportAsset(dstPath, ImportAssetOptions.ForceSynchronousImport);
                    targetClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(dstPath);
                }
                if (targetClip == null) return null;
                copiedCount++;
            }

            // クリップ内のマテリアル参照を差し替え
            var bindings = AnimationUtility.GetObjectReferenceCurveBindings(targetClip);
            bool modified = false;
            for (int i = 0; i < bindings.Length; i++)
            {
                var keys = AnimationUtility.GetObjectReferenceCurve(targetClip, bindings[i]);
                if (keys == null) continue;
                bool curveModified = false;
                for (int k = 0; k < keys.Length; k++)
                {
                    if (keys[k].value is Material m && materialMap.TryGetValue(m, out Material newMat))
                    {
                        keys[k].value = newMat;
                        curveModified = true;
                    }
                }
                if (curveModified)
                {
                    AnimationUtility.SetObjectReferenceCurve(targetClip, bindings[i], keys);
                    modified = true;
                }
            }

            if (modified)
                EditorUtility.SetDirty(targetClip);

            clipMap[srcClip] = targetClip;
            return targetClip;
        }

        private static AnimatorController TryDuplicateControllerIfUsesMappedMaterial(
            AnimatorController srcCtrl,
            Dictionary<Material, Material> materialMap,
            string avatarName,
            string avatarFolder,
            string animFolder,
            AvatarCopySettings settings,
            Dictionary<AnimationClip, AnimationClip> clipMap,
            Dictionary<AnimatorController, AnimatorController> controllerMap,
            ref int copiedCount)
        {
            if (srcCtrl == null) return null;
            if (controllerMap.TryGetValue(srcCtrl, out AnimatorController existing))
                return existing;

            // コントローラ内にマテリアル切替クリップが含まれているか事前確認
            bool hasTargetClip = false;
            var clipsInCtrl = srcCtrl.animationClips;
            for (int i = 0; i < clipsInCtrl.Length; i++)
            {
                if (ClipUsesAnyMappedMaterial(clipsInCtrl[i], materialMap))
                {
                    hasTargetClip = true;
                    break;
                }
            }
            if (!hasTargetClip) return null;

            string srcPath = AssetDatabase.GetAssetPath(srcCtrl);
            if (IsBuiltinOrInvalidAssetPath(srcPath))
                return null;

            AnimatorController targetCtrl;
            if (settings.skipAssetsAlreadyInAvatarFolder && IsPathInsideFolder(srcPath, avatarFolder))
            {
                targetCtrl = srcCtrl;
            }
            else
            {
                if (!EnsureAssetFolderExists(animFolder))
                    return null;

                string formattedName = settings.FormatAssetName(avatarName, srcCtrl.name);
                string dstPath = AssetDatabase.GenerateUniqueAssetPath($"{animFolder}/{formattedName}.controller");
                if (!AssetDatabase.CopyAsset(srcPath, dstPath))
                    return null;

                targetCtrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(dstPath);
                if (targetCtrl == null)
                {
                    AssetDatabase.ImportAsset(dstPath, ImportAssetOptions.ForceSynchronousImport);
                    targetCtrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(dstPath);
                }
                if (targetCtrl == null) return null;
                copiedCount++;
            }

            // コントローラ内の全ステート／BlendTree の Motion を差し替え
            var layers = targetCtrl.layers;
            for (int i = 0; i < layers.Length; i++)
            {
                if (layers[i].stateMachine != null)
                {
                    RemapStateMachineClips(
                        layers[i].stateMachine,
                        materialMap, avatarName, avatarFolder, animFolder, settings, clipMap, ref copiedCount);
                }
            }

            EditorUtility.SetDirty(targetCtrl);
            controllerMap[srcCtrl] = targetCtrl;
            return targetCtrl;
        }

        private static void RemapStateMachineClips(
            AnimatorStateMachine sm,
            Dictionary<Material, Material> materialMap,
            string avatarName,
            string avatarFolder,
            string animFolder,
            AvatarCopySettings settings,
            Dictionary<AnimationClip, AnimationClip> clipMap,
            ref int copiedCount)
        {
            foreach (ChildAnimatorState childState in sm.states)
            {
                AnimatorState st = childState.state;
                if (st == null || st.motion == null) continue;

                if (st.motion is AnimationClip clip)
                {
                    AnimationClip newClip = TryDuplicateClipIfUsesMappedMaterial(
                        clip, materialMap, avatarName, avatarFolder, animFolder, settings, clipMap, ref copiedCount);
                    if (newClip != null && newClip != clip)
                    {
                        st.motion = newClip;
                        EditorUtility.SetDirty(st);
                    }
                }
                else if (st.motion is BlendTree bt)
                {
                    RemapBlendTreeClips(bt, materialMap, avatarName, avatarFolder, animFolder, settings, clipMap, ref copiedCount);
                }
            }

            foreach (ChildAnimatorStateMachine sub in sm.stateMachines)
            {
                if (sub.stateMachine != null)
                {
                    RemapStateMachineClips(sub.stateMachine, materialMap, avatarName, avatarFolder, animFolder, settings, clipMap, ref copiedCount);
                }
            }
        }

        private static void RemapBlendTreeClips(
            BlendTree bt,
            Dictionary<Material, Material> materialMap,
            string avatarName,
            string avatarFolder,
            string animFolder,
            AvatarCopySettings settings,
            Dictionary<AnimationClip, AnimationClip> clipMap,
            ref int copiedCount)
        {
            var children = bt.children;
            bool changed = false;
            for (int i = 0; i < children.Length; i++)
            {
                Motion m = children[i].motion;
                if (m is AnimationClip clip)
                {
                    AnimationClip newClip = TryDuplicateClipIfUsesMappedMaterial(
                        clip, materialMap, avatarName, avatarFolder, animFolder, settings, clipMap, ref copiedCount);
                    if (newClip != null && newClip != clip)
                    {
                        children[i].motion = newClip;
                        changed = true;
                    }
                }
                else if (m is BlendTree subBt)
                {
                    RemapBlendTreeClips(subBt, materialMap, avatarName, avatarFolder, animFolder, settings, clipMap, ref copiedCount);
                }
            }

            if (changed)
            {
                bt.children = children;
                EditorUtility.SetDirty(bt);
            }
        }

        private static void TraverseHierarchy(
            GameObject current,
            HashSet<GameObject> excludedChildRoots,
            Action<GameObject> visitor)
        {
            if (current == null) return;
            visitor(current);

            Transform tr = current.transform;
            for (int i = 0; i < tr.childCount; i++)
            {
                GameObject child = tr.GetChild(i).gameObject;
                if (excludedChildRoots != null && excludedChildRoots.Contains(child))
                    continue;
                TraverseHierarchy(child, excludedChildRoots, visitor);
            }
        }

        private static string GetUniqueFolderPath(string parentFolder, string folderName)
        {
            string basePath = $"{parentFolder}/{folderName}";
            if (!AssetDatabase.IsValidFolder(basePath))
                return basePath;

            for (int i = 2; i < 1000; i++)
            {
                string candidate = $"{parentFolder}/{folderName}_{i}";
                if (!AssetDatabase.IsValidFolder(candidate))
                    return candidate;
            }
            return $"{parentFolder}/{folderName}_{DateTime.Now:HHmmss}";
        }
    }
}
