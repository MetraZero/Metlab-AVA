// v1.0.0
// 「アバター専用コピーをつくるやつ」本体ウィンドウおよび右クリックメニュー。
// メニュー「Tools/Metlab/アバター専用コピーをつくるやつ」から開く。
// タブ構成:
//   [Prefabからコピー]   衣装・素体・髪・小物の Prefab を指定アバター専用に複製（そのままシーン配置も可）
//   [シーンから専用化]   すでに配置済みのアバターをスキャンし、共有のままの Prefab／マテリアルを一括専用化
//   [設定]               アバターフォルダのパス、サブフォルダ名、命名ルール（例: I_ジャンバー）、コピー範囲を設定

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Metlab.AvatarCopy
{
    public class AvatarCopyWindow : EditorWindow
    {
        private class PrefabQueueItem
        {
            public GameObject prefab;
            public string folderName;
            public bool enabled = true;
            public int sharedMaterialCount = -1;
        }

        private static readonly string[] TabLabels =
        {
            "Prefabからコピー",
            "シーンから専用化",
            "設定"
        };

        private static readonly string[] NamingModeLabels =
        {
            "元の名前のまま（例: ジャンバー）",
            "アバター1文字目_元の名前（例: I_ジャンバー）",
            "アバター名_元の名前（例: IncomeMary_ジャンバー）",
            "カスタム書式"
        };

        private AvatarCopySettings _settings;
        private int _tabIndex = 0;

        // アバター選択
        private List<string> _avatarFolders = new List<string>();
        private string _newAvatarName = "";
        private bool _showNewAvatarBox = false;

        // タブ1: Prefabからコピー
        private readonly List<PrefabQueueItem> _prefabQueue = new List<PrefabQueueItem>();
        private GameObject _scenePlaceParent;
        private Vector2 _tab1Scroll;

        // タブ2: シーンから専用化
        private GameObject _sceneAvatarRoot;
        private List<SceneScanEntry> _scanEntries = new List<SceneScanEntry>();
        private readonly HashSet<GameObject> _expandedEntries = new HashSet<GameObject>();
        private bool _showOnlyNeedsAction = false;
        private bool _hasScanned = false;
        private Vector2 _tab2Scroll;

        // タブ3: 設定
        private Vector2 _tab3Scroll;

        // 実行結果・ステータス
        private readonly List<CopyExecutionResult> _lastResults = new List<CopyExecutionResult>();
        private string _statusMessage = "";
        private MessageType _statusType = MessageType.None;
        private string _lastOutputFolder = "";

        // GUI スタイル
        private GUIStyle _dropAreaStyle;
        private GUIStyle _badgeWarnStyle;
        private GUIStyle _badgeOkStyle;
        private GUIStyle _miniDimStyle;

        // =============================================================
        //  メニュー登録
        // =============================================================

        [MenuItem("Tools/Metlab/アバター専用コピーをつくるやつ")]
        public static void Open()
        {
            var win = GetWindow<AvatarCopyWindow>();
            win.titleContent = new GUIContent("アバター専用コピーをつくるやつ");
            win.minSize = new Vector2(560, 540);
            win.Show();
        }

        [MenuItem("Assets/Metlab/アバター専用コピーをつくる", false, 2000)]
        private static void OpenFromProjectContext()
        {
            var prefabs = GetSelectedPrefabAssets();
            var win = GetWindow<AvatarCopyWindow>();
            win.titleContent = new GUIContent("アバター専用コピーをつくるやつ");
            win.minSize = new Vector2(560, 540);
            win._tabIndex = 0;
            win.AddPrefabsToQueue(prefabs);
            win.Show();
            win.Focus();
        }

        [MenuItem("Assets/Metlab/アバター専用コピーをつくる", true)]
        private static bool ValidateOpenFromProjectContext()
        {
            return GetSelectedPrefabAssets().Count > 0;
        }

        [MenuItem("GameObject/Metlab/このアバターを専用コピー・チェックする", false, 49)]
        private static void OpenFromHierarchyContext()
        {
            GameObject selected = Selection.activeGameObject;
            if (selected == null) return;

            GameObject avatarRoot = AvatarCopyCore.FindAvatarRootFromSelection(selected);
            var win = GetWindow<AvatarCopyWindow>();
            win.titleContent = new GUIContent("アバター専用コピーをつくるやつ");
            win.minSize = new Vector2(560, 540);
            win._tabIndex = 1;
            win._sceneAvatarRoot = avatarRoot;
            win.TryMatchAvatarNameFromSceneObject(avatarRoot);
            win.RunSceneScan();
            win.Show();
            win.Focus();
        }

        [MenuItem("GameObject/Metlab/このアバターを専用コピー・チェックする", true)]
        private static bool ValidateOpenFromHierarchyContext()
        {
            return Selection.activeGameObject != null &&
                   !EditorUtility.IsPersistent(Selection.activeGameObject);
        }

        private static List<GameObject> GetSelectedPrefabAssets()
        {
            var list = new List<GameObject>();
            foreach (UnityEngine.Object obj in Selection.objects)
            {
                if (obj is GameObject go && EditorUtility.IsPersistent(go))
                {
                    list.Add(go);
                }
            }
            return list;
        }

        // =============================================================
        //  ライフサイクル
        // =============================================================

        private void OnEnable()
        {
            _settings = AvatarCopySettings.Load();
            RefreshAvatarFolders();

            if (_sceneAvatarRoot == null && Selection.activeGameObject != null &&
                !EditorUtility.IsPersistent(Selection.activeGameObject))
            {
                _sceneAvatarRoot = AvatarCopyCore.FindAvatarRootFromSelection(Selection.activeGameObject);
            }
        }

        private void RefreshAvatarFolders()
        {
            _avatarFolders = AvatarCopyCore.GetAvatarFolderNames(_settings.avatarRootPath);

            if (string.IsNullOrEmpty(_settings.selectedAvatarName) && _avatarFolders.Count > 0)
            {
                _settings.selectedAvatarName = _avatarFolders[0];
                _settings.Save();
            }

            RefreshQueueSharedMaterialCounts();
        }

        private void RefreshQueueSharedMaterialCounts()
        {
            string avatarFolder = _settings != null
                ? _settings.GetAvatarFolderPath(_settings.selectedAvatarName)
                : "";

            for (int i = 0; i < _prefabQueue.Count; i++)
            {
                if (_prefabQueue[i].prefab != null)
                {
                    _prefabQueue[i].sharedMaterialCount =
                        AvatarCopyCore.CountExternalMaterialsInPrefab(_prefabQueue[i].prefab, avatarFolder);
                }
            }
        }

        private void EnsureStyles()
        {
            if (_dropAreaStyle == null)
            {
                _dropAreaStyle = new GUIStyle(EditorStyles.helpBox)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 12,
                    fontStyle = FontStyle.Bold,
                    padding = new RectOffset(12, 12, 16, 16)
                };
            }

            if (_badgeWarnStyle == null)
            {
                _badgeWarnStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    fontStyle = FontStyle.Bold
                };
                _badgeWarnStyle.normal.textColor = EditorGUIUtility.isProSkin
                    ? new Color(1f, 0.72f, 0.30f)
                    : new Color(0.75f, 0.35f, 0.0f);
            }

            if (_badgeOkStyle == null)
            {
                _badgeOkStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    fontStyle = FontStyle.Bold
                };
                _badgeOkStyle.normal.textColor = EditorGUIUtility.isProSkin
                    ? new Color(0.42f, 0.90f, 0.52f)
                    : new Color(0.10f, 0.55f, 0.20f);
            }

            if (_miniDimStyle == null)
            {
                _miniDimStyle = new GUIStyle(EditorStyles.miniLabel);
                _miniDimStyle.normal.textColor = EditorGUIUtility.isProSkin
                    ? new Color(0.72f, 0.72f, 0.72f)
                    : new Color(0.35f, 0.35f, 0.35f);
            }
        }

        // =============================================================
        //  メイン GUI
        // =============================================================

        private void OnGUI()
        {
            if (_settings == null) _settings = AvatarCopySettings.Load();
            EnsureStyles();

            DrawAvatarSelectorHeader();

            EditorGUILayout.Space(4);
            int newTab = GUILayout.Toolbar(_tabIndex, TabLabels, GUILayout.Height(26));
            if (newTab != _tabIndex)
            {
                _tabIndex = newTab;
                if (_tabIndex == 0) RefreshQueueSharedMaterialCounts();
            }

            EditorGUILayout.Space(6);

            switch (_tabIndex)
            {
                case 0:
                    DrawPrefabCopyTab();
                    break;
                case 1:
                    DrawSceneIsolateTab();
                    break;
                case 2:
                    DrawSettingsTab();
                    break;
            }

            DrawFooterStatusBar();
        }

        // =============================================================
        //  上部共通：対象アバター選択ヘッダー
        // =============================================================

        private void DrawAvatarSelectorHeader()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("対象アバター", EditorStyles.boldLabel, GUILayout.Width(90));

                    bool rootExists = AssetDatabase.IsValidFolder(_settings.avatarRootPath);
                    if (!rootExists)
                    {
                        EditorGUILayout.LabelField($"親フォルダ未作成: {_settings.avatarRootPath}", _badgeWarnStyle);
                        if (GUILayout.Button("作成", GUILayout.Width(54)))
                        {
                            if (AvatarCopyCore.EnsureAssetFolderExists(_settings.avatarRootPath))
                                RefreshAvatarFolders();
                        }
                    }
                    else if (_avatarFolders.Count == 0)
                    {
                        EditorGUILayout.LabelField("（アバターフォルダがありません）", _miniDimStyle);
                    }
                    else
                    {
                        int currentIdx = _avatarFolders.FindIndex(
                            n => n.Equals(_settings.selectedAvatarName, StringComparison.OrdinalIgnoreCase));
                        if (currentIdx < 0) currentIdx = 0;

                        int nextIdx = EditorGUILayout.Popup(currentIdx, _avatarFolders.ToArray());
                        if (nextIdx >= 0 && nextIdx < _avatarFolders.Count)
                        {
                            string picked = _avatarFolders[nextIdx];
                            if (!picked.Equals(_settings.selectedAvatarName, StringComparison.Ordinal))
                            {
                                _settings.selectedAvatarName = picked;
                                _settings.Save();
                                RefreshQueueSharedMaterialCounts();
                                if (_hasScanned && _sceneAvatarRoot != null)
                                    RunSceneScan();
                            }
                        }
                    }

                    if (GUILayout.Button("更新", GUILayout.Width(44)))
                    {
                        RefreshAvatarFolders();
                    }

                    if (GUILayout.Button(_showNewAvatarBox ? "閉じる" : "＋新規", GUILayout.Width(60)))
                    {
                        _showNewAvatarBox = !_showNewAvatarBox;
                        if (_showNewAvatarBox && string.IsNullOrEmpty(_newAvatarName) && _sceneAvatarRoot != null)
                        {
                            _newAvatarName = AvatarCopySettings.SanitizeFileName(_sceneAvatarRoot.name);
                        }
                    }
                }

                // 新規アバターフォルダ作成エリア
                if (_showNewAvatarBox)
                {
                    EditorGUILayout.Space(4);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField("新規アバター名", GUILayout.Width(90));
                        _newAvatarName = EditorGUILayout.TextField(_newAvatarName);

                        using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(_newAvatarName)))
                        {
                            if (GUILayout.Button("フォルダ作成して選択", GUILayout.Width(140)))
                            {
                                CreateAndSelectNewAvatarFolder(_newAvatarName);
                            }
                        }
                    }
                }

                // 保存先とファイル名のプレビュー表示
                string avatarName = _settings.selectedAvatarName;
                if (!string.IsNullOrEmpty(avatarName))
                {
                    bool direct = _tabIndex == 0 && _settings.saveDirectlyUnderAvatarFolder;
                    string parentPreview = _settings.GetItemParentFolderPath(avatarName, direct);
                    string sampleFile = _settings.FormatAssetName(avatarName, "ジャンバー");
                    string matSub = _settings.createMaterialsSubFolder ? "/Materials" : "";

                    EditorGUILayout.LabelField(
                        $"保存先: {parentPreview}/（対象名）/{sampleFile}.prefab  |  マテリアル: …{matSub}/{sampleFile}.mat",
                        _miniDimStyle);
                }
            }
        }

        private void CreateAndSelectNewAvatarFolder(string rawName)
        {
            string safeName = AvatarCopySettings.SanitizeFileName(rawName);
            if (string.IsNullOrEmpty(safeName))
            {
                SetStatus("アバター名に使用できる文字を入力してください。", MessageType.Warning);
                return;
            }

            if (!AvatarCopyCore.EnsureAssetFolderExists(_settings.avatarRootPath))
            {
                SetStatus($"親フォルダの作成に失敗しました: {_settings.avatarRootPath}", MessageType.Error);
                return;
            }

            string folderPath = _settings.GetAvatarFolderPath(safeName);
            if (AvatarCopyCore.EnsureAssetFolderExists(folderPath))
            {
                _settings.selectedAvatarName = safeName;
                _settings.Save();
                _newAvatarName = "";
                _showNewAvatarBox = false;
                RefreshAvatarFolders();
                SetStatus($"アバターフォルダを作成しました: {folderPath}", MessageType.Info);
            }
            else
            {
                SetStatus($"アバターフォルダの作成に失敗しました: {folderPath}", MessageType.Error);
            }
        }

        // =============================================================
        //  タブ1: Prefabからコピー（着せる前の専用コピー）
        // =============================================================

        private void DrawPrefabCopyTab()
        {
            EditorGUILayout.HelpBox(
                "衣装・素体・髪・小物などの Prefab を下の枠へドラッグ＆ドロップすると、\n" +
                "指定アバター専用に Prefab とマテリアルを丸ごと複製し、参照を自動で差し替えます（FBX はコピーしません）。",
                MessageType.Info);

            // ドラッグ＆ドロップエリア
            Rect dropRect = GUILayoutUtility.GetRect(0f, 54f, GUILayout.ExpandWidth(true));
            GUI.Box(dropRect, "ここに Prefab（複数可・フォルダ可）をドラッグ＆ドロップ", _dropAreaStyle);
            HandlePrefabDropArea(dropRect);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Projectで選択中のPrefabを追加"))
                {
                    var selected = GetSelectedPrefabAssets();
                    if (selected.Count == 0)
                        SetStatus("Project ウィンドウで Prefab を選択してから押してください。", MessageType.Warning);
                    else
                        AddPrefabsToQueue(selected);
                }

                using (new EditorGUI.DisabledScope(_prefabQueue.Count == 0))
                {
                    if (GUILayout.Button("リストをクリア", GUILayout.Width(110)))
                    {
                        _prefabQueue.Clear();
                    }
                }
            }

            EditorGUILayout.Space(4);

            // コピー予定リスト
            using (var scroll = new EditorGUILayout.ScrollViewScope(_tab1Scroll))
            {
                _tab1Scroll = scroll.scrollPosition;

                if (_prefabQueue.Count == 0)
                {
                    EditorGUILayout.LabelField("コピー対象の Prefab がまだ入っていません。", _miniDimStyle);
                }
                else
                {
                    int removeIdx = -1;
                    for (int i = 0; i < _prefabQueue.Count; i++)
                    {
                        PrefabQueueItem item = _prefabQueue[i];
                        if (item.prefab == null)
                        {
                            removeIdx = i;
                            continue;
                        }

                        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                        {
                            using (new EditorGUILayout.HorizontalScope())
                            {
                                item.enabled = EditorGUILayout.Toggle(item.enabled, GUILayout.Width(18));
                                EditorGUILayout.ObjectField(item.prefab, typeof(GameObject), false);

                                string matBadge = item.sharedMaterialCount >= 0
                                    ? $"共有マテリアル {item.sharedMaterialCount}件"
                                    : "";
                                EditorGUILayout.LabelField(matBadge, _miniDimStyle, GUILayout.Width(115));

                                if (GUILayout.Button("×", GUILayout.Width(24)))
                                    removeIdx = i;
                            }

                            using (new EditorGUILayout.HorizontalScope())
                            {
                                EditorGUILayout.LabelField("作成フォルダ名", GUILayout.Width(96));
                                item.folderName = EditorGUILayout.TextField(item.folderName);
                            }
                        }
                    }

                    if (removeIdx >= 0)
                        _prefabQueue.RemoveAt(removeIdx);
                }
            }

            EditorGUILayout.Space(4);

            // 実行時オプション
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                bool direct = EditorGUILayout.ToggleLeft(
                    "アバターフォルダ直下に作成する（素体コピーなど、サブフォルダを挟まないとき）",
                    _settings.saveDirectlyUnderAvatarFolder);
                if (direct != _settings.saveDirectlyUnderAvatarFolder)
                {
                    _settings.saveDirectlyUnderAvatarFolder = direct;
                    _settings.Save();
                }

                bool place = EditorGUILayout.ToggleLeft(
                    "コピー後、作成した専用 Prefab をシーンへ自動配置する",
                    _settings.instantiateToSceneAfterCopy);
                if (place != _settings.instantiateToSceneAfterCopy)
                {
                    _settings.instantiateToSceneAfterCopy = place;
                    _settings.Save();
                }

                if (_settings.instantiateToSceneAfterCopy)
                {
                    using (new EditorGUI.IndentLevelScope())
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            _scenePlaceParent = (GameObject)EditorGUILayout.ObjectField(
                                "配置先の親（空欄ならシーン直下）",
                                _scenePlaceParent,
                                typeof(GameObject),
                                true);

                            if (GUILayout.Button("選択中", GUILayout.Width(54)))
                            {
                                if (Selection.activeGameObject != null && !EditorUtility.IsPersistent(Selection.activeGameObject))
                                    _scenePlaceParent = AvatarCopyCore.FindAvatarRootFromSelection(Selection.activeGameObject);
                            }
                        }
                    }
                }
            }

            EditorGUILayout.Space(4);

            int enabledCount = _prefabQueue.Count(x => x.enabled && x.prefab != null);
            bool canRun = enabledCount > 0 && !string.IsNullOrEmpty(_settings.selectedAvatarName);

            using (new EditorGUI.DisabledScope(!canRun))
            {
                if (GUILayout.Button($"選択した {enabledCount} 件を専用コピーする", GUILayout.Height(34)))
                {
                    ExecutePrefabQueueCopy();
                }
            }
        }

        private void HandlePrefabDropArea(Rect dropRect)
        {
            Event evt = Event.current;
            if (!dropRect.Contains(evt.mousePosition))
                return;

            if (evt.type == EventType.DragUpdated || evt.type == EventType.DragPerform)
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;

                if (evt.type == EventType.DragPerform)
                {
                    DragAndDrop.AcceptDrag();
                    var foundPrefabs = new List<GameObject>();

                    foreach (UnityEngine.Object obj in DragAndDrop.objectReferences)
                    {
                        if (obj is GameObject go && EditorUtility.IsPersistent(go))
                        {
                            foundPrefabs.Add(go);
                        }
                        else if (obj is DefaultAsset)
                        {
                            string folderPath = AssetDatabase.GetAssetPath(obj);
                            if (AssetDatabase.IsValidFolder(folderPath))
                            {
                                string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { folderPath });
                                foreach (string guid in guids)
                                {
                                    string p = AssetDatabase.GUIDToAssetPath(guid);
                                    GameObject pf = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                                    if (pf != null) foundPrefabs.Add(pf);
                                }
                            }
                        }
                    }

                    if (foundPrefabs.Count > 0)
                    {
                        AddPrefabsToQueue(foundPrefabs);
                    }
                    else
                    {
                        SetStatus("Prefab アセットまたは Prefab を含むフォルダをドロップしてください。", MessageType.Warning);
                    }
                }

                evt.Use();
            }
        }

        private void AddPrefabsToQueue(IEnumerable<GameObject> prefabs)
        {
            string avatarFolder = _settings.GetAvatarFolderPath(_settings.selectedAvatarName);
            int added = 0;

            foreach (GameObject pf in prefabs)
            {
                if (pf == null) continue;
                if (_prefabQueue.Any(x => x.prefab == pf)) continue;

                _prefabQueue.Add(new PrefabQueueItem
                {
                    prefab = pf,
                    folderName = _settings.FormatFolderName(_settings.selectedAvatarName, pf.name),
                    enabled = true,
                    sharedMaterialCount = AvatarCopyCore.CountExternalMaterialsInPrefab(pf, avatarFolder)
                });
                added++;
            }

            if (added > 0)
                SetStatus($"{added} 件の Prefab を追加しました。", MessageType.Info);
        }

        private void ExecutePrefabQueueCopy()
        {
            var targets = _prefabQueue.Where(x => x.enabled && x.prefab != null).ToList();
            if (targets.Count == 0) return;

            _lastResults.Clear();
            int okCount = 0;
            int totalMats = 0;
            int totalTex = 0;
            int totalAnims = 0;
            string lastFolder = "";
            GameObject lastPlaced = null;

            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    PrefabQueueItem item = targets[i];
                    EditorUtility.DisplayProgressBar(
                        "アバター専用コピー",
                        $"コピー中 ({i + 1}/{targets.Count}): {item.prefab.name}",
                        (float)i / targets.Count);

                    CopyExecutionResult res = AvatarCopyCore.CopyPrefabAssetForAvatar(
                        item.prefab,
                        _settings.selectedAvatarName,
                        _settings,
                        customFolderName: item.folderName,
                        forceDirectUnderAvatar: _settings.saveDirectlyUnderAvatarFolder,
                        instantiateToScene: _settings.instantiateToSceneAfterCopy,
                        sceneParent: _scenePlaceParent != null ? _scenePlaceParent.transform : null);

                    _lastResults.Add(res);
                    if (res.succeeded)
                    {
                        okCount++;
                        totalMats += res.copiedMaterialCount;
                        totalTex += res.copiedTextureCount;
                        totalAnims += res.copiedAnimationCount;
                        lastFolder = res.outputFolderPath;
                        if (res.instantiatedObject != null)
                            lastPlaced = res.instantiatedObject;
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            AssetDatabase.Refresh();
            _lastOutputFolder = lastFolder;

            if (lastPlaced != null)
                Selection.activeGameObject = lastPlaced;

            string detail = $"Prefab {okCount}/{targets.Count}件、マテリアル {totalMats}件";
            if (totalTex > 0) detail += $"、テクスチャ {totalTex}件";
            if (totalAnims > 0) detail += $"、アニメ {totalAnims}件";

            if (okCount == targets.Count)
            {
                SetStatus($"専用コピーが完了しました！（{detail}）", MessageType.Info);
            }
            else
            {
                string firstErr = _lastResults.FirstOrDefault(r => !r.succeeded)?.errorMessage ?? "詳細は Console を確認してください";
                SetStatus($"一部コピーに失敗しました（{detail}）: {firstErr}", MessageType.Warning);
            }
        }

        // =============================================================
        //  タブ2: シーンから専用化（すでに着せてある衣装をチェック＆独立化）
        // =============================================================

        private void DrawSceneIsolateTab()
        {
            EditorGUILayout.HelpBox(
                "シーン上のアバターをスキャンして、共有のままになっている Prefab やマテリアルを見つけ出します。\n" +
                "すでに着せて調整済みの衣装も、位置や設定を保ったままこのアバター専用に切り替えられます。",
                MessageType.Info);

            using (new EditorGUILayout.HorizontalScope())
            {
                GameObject newRoot = (GameObject)EditorGUILayout.ObjectField(
                    "シーン上のアバター", _sceneAvatarRoot, typeof(GameObject), true);
                if (newRoot != _sceneAvatarRoot)
                {
                    _sceneAvatarRoot = newRoot;
                    _hasScanned = false;
                    _scanEntries.Clear();
                    TryMatchAvatarNameFromSceneObject(_sceneAvatarRoot);
                }

                if (GUILayout.Button("選択中から取得", GUILayout.Width(104)))
                {
                    if (Selection.activeGameObject != null && !EditorUtility.IsPersistent(Selection.activeGameObject))
                    {
                        _sceneAvatarRoot = AvatarCopyCore.FindAvatarRootFromSelection(Selection.activeGameObject);
                        TryMatchAvatarNameFromSceneObject(_sceneAvatarRoot);
                        RunSceneScan();
                    }
                    else
                    {
                        SetStatus("Hierarchy でアバターまたは衣装を選択してから押してください。", MessageType.Warning);
                    }
                }

                using (new EditorGUI.DisabledScope(_sceneAvatarRoot == null))
                {
                    if (GUILayout.Button("スキャン", GUILayout.Width(72)))
                    {
                        RunSceneScan();
                    }
                }
            }

            // シーンのアバター名に対応するフォルダがまだ無いときの便利ボタン
            if (_sceneAvatarRoot != null &&
                !string.IsNullOrEmpty(_sceneAvatarRoot.name) &&
                !_avatarFolders.Any(n => n.Equals(_sceneAvatarRoot.name, StringComparison.OrdinalIgnoreCase)))
            {
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    EditorGUILayout.LabelField(
                        $"「{_sceneAvatarRoot.name}」用のアバターフォルダがまだありません。",
                        _miniDimStyle);
                    if (GUILayout.Button("この名前でフォルダ作成", GUILayout.Width(148)))
                    {
                        CreateAndSelectNewAvatarFolder(_sceneAvatarRoot.name);
                        RunSceneScan();
                    }
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                _showOnlyNeedsAction = EditorGUILayout.ToggleLeft("要対応（共有あり）のみ表示", _showOnlyNeedsAction, GUILayout.Width(190));
                GUILayout.FlexibleSpace();
                if (_hasScanned && _scanEntries.Count > 0)
                {
                    if (GUILayout.Button("要対応をすべて選択", GUILayout.Width(128)))
                    {
                        foreach (var e in _scanEntries) e.selected = e.NeedsAction;
                    }
                    if (GUILayout.Button("全解除", GUILayout.Width(60)))
                    {
                        foreach (var e in _scanEntries) e.selected = false;
                    }
                }
            }

            EditorGUILayout.Space(4);

            // スキャン結果一覧
            using (var scroll = new EditorGUILayout.ScrollViewScope(_tab2Scroll))
            {
                _tab2Scroll = scroll.scrollPosition;

                if (!_hasScanned)
                {
                    EditorGUILayout.LabelField("「スキャン」ボタンを押すと、アバター内の共有素材をチェックします。", _miniDimStyle);
                }
                else if (_scanEntries.Count == 0)
                {
                    EditorGUILayout.LabelField("対象が見つかりませんでした。", _miniDimStyle);
                }
                else
                {
                    int shownCount = 0;
                    foreach (SceneScanEntry entry in _scanEntries)
                    {
                        if (entry.targetObject == null) continue;
                        if (_showOnlyNeedsAction && !entry.NeedsAction) continue;

                        shownCount++;
                        DrawSceneScanEntryRow(entry);
                    }

                    if (shownCount == 0)
                    {
                        EditorGUILayout.HelpBox("すべての衣装・マテリアルがこのアバター専用になっています！", MessageType.Info);
                    }
                }
            }

            EditorGUILayout.Space(4);

            // 専用化オプション＆実行ボタン
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                bool makePrefab = EditorGUILayout.ToggleLeft(
                    "専用 Prefab も作成して差し替える（OFF の場合はマテリアルのみ専用コピー＆差し替え）",
                    _settings.createPrefabWhenIsolatingScene);
                if (makePrefab != _settings.createPrefabWhenIsolatingScene)
                {
                    _settings.createPrefabWhenIsolatingScene = makePrefab;
                    _settings.Save();
                }
            }

            int selectedCount = _scanEntries.Count(e => e.selected && e.targetObject != null);
            bool canIsolate = _hasScanned && selectedCount > 0 && !string.IsNullOrEmpty(_settings.selectedAvatarName);

            using (new EditorGUI.DisabledScope(!canIsolate))
            {
                if (GUILayout.Button($"チェックした {selectedCount} 件をアバター専用にする", GUILayout.Height(34)))
                {
                    ExecuteSceneIsolation();
                }
            }
        }

        private void DrawSceneScanEntryRow(SceneScanEntry entry)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    entry.selected = EditorGUILayout.Toggle(entry.selected, GUILayout.Width(18));

                    bool expanded = _expandedEntries.Contains(entry.targetObject);
                    bool nextExpanded = EditorGUILayout.Foldout(expanded, entry.displayName, true);
                    if (nextExpanded != expanded)
                    {
                        if (nextExpanded) _expandedEntries.Add(entry.targetObject);
                        else _expandedEntries.Remove(entry.targetObject);
                    }

                    GUILayout.FlexibleSpace();

                    if (entry.NeedsAction)
                    {
                        var badges = new List<string>();
                        if (entry.isPrefabShared) badges.Add("共有Prefab");
                        if (entry.sharedMaterials.Count > 0) badges.Add($"共有マテリアル {entry.sharedMaterials.Count}件");
                        EditorGUILayout.LabelField("⚠ " + string.Join(" / ", badges), _badgeWarnStyle, GUILayout.Width(210));
                    }
                    else
                    {
                        EditorGUILayout.LabelField("✓ 専用化済み", _badgeOkStyle, GUILayout.Width(90));
                    }

                    if (GUILayout.Button("選択", GUILayout.Width(42)))
                    {
                        Selection.activeGameObject = entry.targetObject;
                        EditorGUIUtility.PingObject(entry.targetObject);
                    }
                }

                if (_expandedEntries.Contains(entry.targetObject))
                {
                    using (new EditorGUI.IndentLevelScope())
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            EditorGUILayout.LabelField("保存先フォルダ名", GUILayout.Width(115));
                            entry.folderName = EditorGUILayout.TextField(entry.folderName);
                        }

                        if (!string.IsNullOrEmpty(entry.sourcePrefabPath))
                        {
                            string pfStatus = entry.isPrefabShared ? "（外部・共有）" : "（専用済み）";
                            EditorGUILayout.LabelField($"元Prefab{pfStatus}: {entry.sourcePrefabPath}", _miniDimStyle);
                        }

                        if (!entry.canCreateIndependentPrefab && !string.IsNullOrEmpty(entry.prefabBlockedReason))
                        {
                            EditorGUILayout.LabelField($"※ {entry.prefabBlockedReason}", _badgeWarnStyle);
                        }

                        if (entry.sharedMaterials.Count > 0)
                        {
                            EditorGUILayout.LabelField($"共有マテリアル ({entry.sharedMaterials.Count}件):", EditorStyles.miniBoldLabel);
                            for (int i = 0; i < entry.sharedMaterials.Count; i++)
                            {
                                Material m = entry.sharedMaterials[i];
                                if (m == null) continue;
                                EditorGUILayout.LabelField($"・{m.name}  ({AssetDatabase.GetAssetPath(m)})", _miniDimStyle);
                            }
                        }

                        if (entry.dedicatedMaterials.Count > 0)
                        {
                            EditorGUILayout.LabelField($"専用済みマテリアル: {entry.dedicatedMaterials.Count}件", _miniDimStyle);
                        }
                    }
                }
            }
        }

        private void TryMatchAvatarNameFromSceneObject(GameObject avatarRoot)
        {
            if (avatarRoot == null) return;

            string match = _avatarFolders.FirstOrDefault(
                n => n.Equals(avatarRoot.name, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(match))
            {
                _settings.selectedAvatarName = match;
                _settings.Save();
            }
        }

        private void RunSceneScan()
        {
            if (_sceneAvatarRoot == null) return;

            _scanEntries = AvatarCopyCore.ScanAvatarInScene(
                _sceneAvatarRoot,
                _settings.selectedAvatarName,
                _settings);
            _hasScanned = true;

            int needCount = _scanEntries.Count(e => e.NeedsAction);
            if (needCount > 0)
                SetStatus($"スキャン完了：共有のままの項目が {needCount} 件見つかりました。", MessageType.Info);
            else
                SetStatus("スキャン完了：すべてこのアバター専用になっています。", MessageType.Info);
        }

        private void ExecuteSceneIsolation()
        {
            var targets = _scanEntries.Where(e => e.selected && e.targetObject != null).ToList();
            if (targets.Count == 0) return;

            // 子衣装から先に専用化してから最後にアバター本体を処理する（Prefab接続の競合を防ぐ）
            targets.Sort((a, b) => a.isAvatarRoot.CompareTo(b.isAvatarRoot));

            var childGroupObjects = _scanEntries
                .Where(e => !e.isAvatarRoot && e.targetObject != null)
                .Select(e => e.targetObject)
                .ToList();

            _lastResults.Clear();
            int okCount = 0;
            int totalMats = 0;
            int totalPrefabs = 0;
            string lastFolder = "";

            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    SceneScanEntry entry = targets[i];
                    EditorUtility.DisplayProgressBar(
                        "アバター専用化",
                        $"処理中 ({i + 1}/{targets.Count}): {entry.displayName}",
                        (float)i / targets.Count);

                    CopyExecutionResult res = AvatarCopyCore.IsolateSceneEntry(
                        entry,
                        _settings.selectedAvatarName,
                        _settings,
                        createDedicatedPrefab: _settings.createPrefabWhenIsolatingScene,
                        excludedChildGroupsForRoot: childGroupObjects);

                    _lastResults.Add(res);
                    if (res.succeeded)
                    {
                        okCount++;
                        totalMats += res.copiedMaterialCount;
                        if (!string.IsNullOrEmpty(res.createdPrefabPath))
                            totalPrefabs++;
                        lastFolder = res.outputFolderPath;
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            AssetDatabase.Refresh();
            _lastOutputFolder = lastFolder;

            // 状態を再スキャンして最新化
            RunSceneScan();

            string summary = $"専用化が完了しました！（対象 {okCount}/{targets.Count}件、新規Prefab {totalPrefabs}件、マテリアル {totalMats}件）";
            SetStatus(summary, okCount == targets.Count ? MessageType.Info : MessageType.Warning);
        }

        // =============================================================
        //  タブ3: 設定
        // =============================================================

        private void DrawSettingsTab()
        {
            using (var scroll = new EditorGUILayout.ScrollViewScope(_tab3Scroll))
            {
                _tab3Scroll = scroll.scrollPosition;
                bool changed = false;

                // --- パス設定 ---
                EditorGUILayout.LabelField("保存先パス設定", EditorStyles.boldLabel);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        string newRoot = EditorGUILayout.TextField("アバター基準フォルダ", _settings.avatarRootPath);
                        if (newRoot != _settings.avatarRootPath)
                        {
                            _settings.avatarRootPath = newRoot;
                            changed = true;
                        }

                        if (GUILayout.Button("選択...", GUILayout.Width(60)))
                        {
                            string absInitial = Path.GetFullPath(
                                AssetDatabase.IsValidFolder(_settings.avatarRootPath)
                                    ? _settings.avatarRootPath
                                    : "Assets");
                            string picked = EditorUtility.OpenFolderPanel("アバター基準フォルダを選択", absInitial, "");
                            if (!string.IsNullOrEmpty(picked))
                            {
                                string assetRel = ToProjectRelativeAssetPath(picked);
                                if (!string.IsNullOrEmpty(assetRel))
                                {
                                    _settings.avatarRootPath = assetRel;
                                    changed = true;
                                }
                                else
                                {
                                    SetStatus("この Unity プロジェクトの Assets フォルダ内を選択してください。", MessageType.Warning);
                                }
                            }
                        }
                    }

                    string newSub = EditorGUILayout.TextField(
                        new GUIContent("衣装用サブフォルダ名", "空欄にするとアバターフォルダ直下にアイテムごとのフォルダを作成します。"),
                        _settings.subFolderName);
                    if (newSub != _settings.subFolderName)
                    {
                        _settings.subFolderName = newSub;
                        changed = true;
                    }

                    bool matSub = EditorGUILayout.ToggleLeft(
                        "衣装フォルダの中に「Materials」フォルダを作ってマテリアルをまとめる",
                        _settings.createMaterialsSubFolder);
                    if (matSub != _settings.createMaterialsSubFolder)
                    {
                        _settings.createMaterialsSubFolder = matSub;
                        changed = true;
                    }
                }

                EditorGUILayout.Space(8);

                // --- ファイル名の付け方 ---
                EditorGUILayout.LabelField("ファイル名の付け方", EditorStyles.boldLabel);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    int modeIdx = (int)_settings.namingMode;
                    int nextModeIdx = EditorGUILayout.Popup("命名ルール", modeIdx, NamingModeLabels);
                    if (nextModeIdx != modeIdx)
                    {
                        _settings.namingMode = (AssetNamingMode)nextModeIdx;
                        changed = true;
                    }

                    if (_settings.namingMode == AssetNamingMode.Custom)
                    {
                        string fmt = EditorGUILayout.TextField("カスタム書式", _settings.customNameFormat);
                        if (fmt != _settings.customNameFormat)
                        {
                            _settings.customNameFormat = fmt;
                            changed = true;
                        }
                        EditorGUILayout.LabelField(
                            "使えるタグ:  {avatar} = アバター名  /  {initial} = 1文字目  /  {name} = 元の名前",
                            _miniDimStyle);
                    }

                    if (_settings.namingMode == AssetNamingMode.InitialPrefix ||
                        _settings.namingMode == AssetNamingMode.Custom)
                    {
                        bool upper = EditorGUILayout.ToggleLeft("1文字目が英小文字なら大文字にする（例: income → I）", _settings.uppercaseInitial);
                        if (upper != _settings.uppercaseInitial)
                        {
                            _settings.uppercaseInitial = upper;
                            changed = true;
                        }
                    }

                    if (_settings.namingMode != AssetNamingMode.Original)
                    {
                        bool avoidDup = EditorGUILayout.ToggleLeft(
                            "すでに同じ頭文字が付いていたら重複させない（I_I_ジャンバー を防ぐ）",
                            _settings.avoidDuplicatePrefix);
                        if (avoidDup != _settings.avoidDuplicatePrefix)
                        {
                            _settings.avoidDuplicatePrefix = avoidDup;
                            changed = true;
                        }

                        bool applyFolder = EditorGUILayout.ToggleLeft(
                            "作成する衣装フォルダ名にも同じ命名ルールを適用する",
                            _settings.applyNamingToFolder);
                        if (applyFolder != _settings.applyNamingToFolder)
                        {
                            _settings.applyNamingToFolder = applyFolder;
                            changed = true;
                        }
                    }

                    // リアルタイムプレビュー
                    string previewAvatar = string.IsNullOrEmpty(_settings.selectedAvatarName)
                        ? "IncomeMary"
                        : _settings.selectedAvatarName;
                    string previewName = _settings.FormatAssetName(previewAvatar, "ジャンバー");
                    string previewFolder = _settings.FormatFolderName(previewAvatar, "ジャンバー");
                    EditorGUILayout.Space(2);
                    EditorGUILayout.HelpBox(
                        $"プレビュー（アバター「{previewAvatar}」／元名「ジャンバー」の場合）\n" +
                        $"フォルダ名: {previewFolder}\n" +
                        $"ファイル名: {previewName}.prefab  /  {previewName}.mat",
                        MessageType.None);
                }

                EditorGUILayout.Space(8);

                // --- コピー範囲オプション ---
                EditorGUILayout.LabelField("コピー対象オプション", EditorStyles.boldLabel);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    bool copyTex = EditorGUILayout.ToggleLeft(
                        "テクスチャ画像も一緒にコピーして差し替える（通常はOFF推奨：容量節約のため）",
                        _settings.copyTextures);
                    if (copyTex != _settings.copyTextures)
                    {
                        _settings.copyTextures = copyTex;
                        changed = true;
                    }

                    bool copyAnim = EditorGUILayout.ToggleLeft(
                        "マテリアル切替アニメ（.anim / .controller）も一緒にコピーして差し替える",
                        _settings.copyMaterialAnimations);
                    if (copyAnim != _settings.copyMaterialAnimations)
                    {
                        _settings.copyMaterialAnimations = copyAnim;
                        changed = true;
                    }

                    bool skipInAvatar = EditorGUILayout.ToggleLeft(
                        "すでにこのアバターフォルダ内にある素材はコピーせずスキップする（推奨）",
                        _settings.skipAssetsAlreadyInAvatarFolder);
                    if (skipInAvatar != _settings.skipAssetsAlreadyInAvatarFolder)
                    {
                        _settings.skipAssetsAlreadyInAvatarFolder = skipInAvatar;
                        changed = true;
                    }

                    EditorGUILayout.LabelField("※ FBX モデル本体はプロジェクト容量を抑えるためコピーしません。", _miniDimStyle);
                }

                EditorGUILayout.Space(10);

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("設定を初期値に戻す", GUILayout.Width(150)))
                    {
                        if (EditorUtility.DisplayDialog(
                            "設定のリセット",
                            "保存先パスや命名ルールを初期値に戻しますか？",
                            "戻す",
                            "キャンセル"))
                        {
                            _settings.ResetToDefault();
                            RefreshAvatarFolders();
                            SetStatus("設定を初期値に戻しました。", MessageType.Info);
                        }
                    }
                }

                if (changed)
                {
                    _settings.Save();
                    RefreshAvatarFolders();
                }
            }
        }

        // =============================================================
        //  下部ステータスバー
        // =============================================================

        private void DrawFooterStatusBar()
        {
            if (string.IsNullOrEmpty(_statusMessage))
                return;

            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                GUIStyle msgStyle = _statusType == MessageType.Error || _statusType == MessageType.Warning
                    ? _badgeWarnStyle
                    : EditorStyles.miniLabel;

                EditorGUILayout.LabelField(_statusMessage, msgStyle, GUILayout.ExpandWidth(true));

                if (!string.IsNullOrEmpty(_lastOutputFolder) && AssetDatabase.IsValidFolder(_lastOutputFolder))
                {
                    if (GUILayout.Button("保存先を開く", GUILayout.Width(86)))
                    {
                        UnityEngine.Object folderObj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(_lastOutputFolder);
                        if (folderObj != null)
                        {
                            Selection.activeObject = folderObj;
                            EditorGUIUtility.PingObject(folderObj);
                        }
                    }
                }
            }
        }

        private void SetStatus(string message, MessageType type)
        {
            _statusMessage = message;
            _statusType = type;
            Repaint();
        }

        private static string ToProjectRelativeAssetPath(string absolutePath)
        {
            string projAssets = Path.GetFullPath(Application.dataPath).Replace('\\', '/').TrimEnd('/');
            string target = Path.GetFullPath(absolutePath).Replace('\\', '/').TrimEnd('/');

            if (target.Equals(projAssets, StringComparison.OrdinalIgnoreCase))
                return "Assets";

            if (target.StartsWith(projAssets + "/", StringComparison.OrdinalIgnoreCase))
                return "Assets" + target.Substring(projAssets.Length);

            return "";
        }
    }
}
