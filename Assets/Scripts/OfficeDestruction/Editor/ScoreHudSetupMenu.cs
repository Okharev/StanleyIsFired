using System;
using Player;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OfficeDestruction.Editor
{
    public static class ScoreHudSetupMenu
    {
        private const string MenuRoot = "Tools/Office Destruction/";

        [MenuItem(MenuRoot + "Wire Score & Combo HUD in Active Scene")]
        public static void WireActiveScene()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogWarning("[ScoreHudSetup] No loaded active scene to wire.");
                return;
            }

            PropBrokenEventChannelSO propBrokenChannel = FindFirstAsset<PropBrokenEventChannelSO>();
            ScoreChangedEventChannelSo scoreChangedChannel = FindFirstAsset<ScoreChangedEventChannelSo>();

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Wire Score & Combo HUD");

            int changes = 0;

            DestructionScoreManager manager = UnityEngine.Object.FindAnyObjectByType<DestructionScoreManager>(FindObjectsInactive.Include);
            if (manager == null)
            {
                var go = new GameObject("ScoreManager");
                Undo.RegisterCreatedObjectUndo(go, "Create ScoreManager");
                manager = Undo.AddComponent<DestructionScoreManager>(go);
                changes++;
            }

            if (manager != null)
            {
                var so = new SerializedObject(manager);
                if (propBrokenChannel != null && AssignIfNull(so, "_onPropBrokenChannel", propBrokenChannel))
                    changes++;
                if (scoreChangedChannel != null && AssignIfNull(so, "_onScoreChangedChannel", scoreChangedChannel))
                    changes++;
                so.ApplyModifiedProperties();
            }

            FloatingScorePopupSpawner spawner = UnityEngine.Object.FindAnyObjectByType<FloatingScorePopupSpawner>(FindObjectsInactive.Include);
            if (spawner == null && manager != null)
            {
                spawner = Undo.AddComponent<FloatingScorePopupSpawner>(manager.gameObject);
                changes++;
            }

            if (spawner != null)
            {
                var so = new SerializedObject(spawner);
                if (scoreChangedChannel != null && AssignIfNull(so, "_scoreChangedChannel", scoreChangedChannel))
                    changes++;
                if (manager != null && AssignIfNull(so, "_scoreManager", manager))
                    changes++;
                so.ApplyModifiedProperties();
            }

            ScoreDisplayView display = UnityEngine.Object.FindAnyObjectByType<ScoreDisplayView>(FindObjectsInactive.Include);
            TMP_Text scoreNb = FindScoreTextByName("ScoreNb");

            if (display == null && scoreNb != null)
            {
                display = Undo.AddComponent<ScoreDisplayView>(scoreNb.gameObject);
                changes++;
            }

            if (display != null)
            {
                var so = new SerializedObject(display);
                if (scoreNb != null && AssignIfNull(so, "_scoreText", scoreNb))
                    changes++;
                if (scoreChangedChannel != null && AssignIfNull(so, "_scoreChangedChannel", scoreChangedChannel))
                    changes++;
                if (manager != null && AssignIfNull(so, "_scoreManager", manager))
                    changes++;
                so.ApplyModifiedProperties();
            }

            Undo.CollapseUndoOperations(undoGroup);

            if (changes > 0)
            {
                EditorSceneManager.MarkSceneDirty(activeScene);
                Debug.Log($"[ScoreHudSetup] Wired Score & Combo HUD in '{activeScene.name}' ({changes} change(s)). Remember to save the scene.");
            }
            else
            {
                Debug.Log($"[ScoreHudSetup] '{activeScene.name}' already has Score & Combo HUD wired.");
            }

            if (display == null)
            {
                Debug.LogWarning("[ScoreHudSetup] No 'ScoreNb' TMP_Text found; ScoreDisplayView will auto-create a runtime Canvas in Play Mode or you can attach ScoreDisplayView to your score text.");
            }
        }

        [MenuItem(MenuRoot + "Test Score Burst (+$150)", validate = true)]
        private static bool CanTriggerTestBurst() => Application.isPlaying && DestructionScoreManager.Active != null;

        [MenuItem(MenuRoot + "Test Score Burst (+$150)")]
        public static void TriggerTestBurst()
        {
            DestructionScoreManager mgr = DestructionScoreManager.Active;
            if (mgr == null) return;

            Camera cam = Camera.main != null ? Camera.main : UnityEngine.Object.FindAnyObjectByType<Camera>();
            Vector3 pos = cam != null
                ? cam.transform.position + cam.transform.forward * 4f + cam.transform.right * UnityEngine.Random.Range(-1.2f, 1.2f)
                : Vector3.up * 1.5f;

            mgr.RecordBonusDamage(150, pos);
        }

        private static bool AssignIfNull(SerializedObject so, string propName, UnityEngine.Object value)
        {
            SerializedProperty prop = so.FindProperty(propName);
            if (prop == null || prop.objectReferenceValue != null)
                return false;

            prop.objectReferenceValue = value;
            return true;
        }

        private static T FindFirstAsset<T>() where T : UnityEngine.Object
        {
            string[] guids = AssetDatabase.FindAssets($"t:{typeof(T).Name}");
            if (guids == null || guids.Length == 0) return null;
            string path = AssetDatabase.GUIDToAssetPath(guids[0]);
            return AssetDatabase.LoadAssetAtPath<T>(path);
        }

        private static TMP_Text FindScoreTextByName(string objectName)
        {
            TMP_Text[] all = UnityEngine.Object.FindObjectsByType<TMP_Text>(FindObjectsInactive.Include);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && string.Equals(all[i].gameObject.name, objectName, StringComparison.OrdinalIgnoreCase))
                    return all[i];
            }
            return null;
        }
    }
}
