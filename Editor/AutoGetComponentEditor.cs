// Editor/AutoGetComponentEditor.cs (必须放在 Editor 文件夹下)
using System;
using UnityEditor;
using UnityEngine;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine.SceneManagement;

namespace DX.Core.Attributes.Editor
{
    [CustomPropertyDrawer(typeof(AutoGetAttribute))]
    public class AutoGetComponentDrawer : PropertyDrawer
    {
        private const float HelpBoxHeight = 24f;
        private const float Spacing = 2f;

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            float baseHeight = EditorGUI.GetPropertyHeight(property, label, true);

            // 如果类型不合法，或者当前依然为空（说明物体上确实没挂该组件），额外预留警告框高度
            if (NeedsHelpBox(property))
            {
                return baseHeight + HelpBoxHeight + Spacing;
            }
            return baseHeight;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            // 1. 校验字段类型是否合法（必须是 Component 子类且是引用类型）
            if (property.propertyType != SerializedPropertyType.ObjectReference ||
                !typeof(Component).IsAssignableFrom(fieldInfo.FieldType))
            {
                EditorGUI.HelpBox(position, $"[AutoGet] 只能用于继承自 Component 的序列化字段。", MessageType.Error);
                return;
            }

            // 2. 自动查找并赋值逻辑（仅在非运行模式、单选、且当前引用为空时触发）
            if (!Application.isPlaying && !property.serializedObject.isEditingMultipleObjects)
            {
                if (property.serializedObject.targetObject is Component targetComponent)
                {
                    var attr = (AutoGetAttribute)attribute;
                    var current = property.objectReferenceValue as Component;

                    // 当引用为空、Missing、或不属于当前合法层级时，重新查找
                    if (!IsInScope(targetComponent, current, attr))
                    {
                        Component found = FindComponent(targetComponent, fieldInfo.FieldType, attr);
                        // 仅在值确实发生变化时才应用（若原本不在 Scope 且新物体也找不到，会清空为 null 并触发警告）
                        if (found != current)
                        {
                            property.objectReferenceValue = found;
                            property.serializedObject.ApplyModifiedProperties();
                        }
                    }
                }
            }

            // 3. 计算绘制区域
            bool showWarning = NeedsHelpBox(property);
            Rect fieldRect = position;
            fieldRect.height = EditorGUI.GetPropertyHeight(property, label, true);

            // 4. 绘制属性字段
            EditorGUI.BeginProperty(fieldRect, label, property);

            // 可选：如果你不希望策划/程序手动拖拽修改它，可以取消下面 DisabledScope 的注释使其变为只读
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUI.PropertyField(fieldRect, property, label, true);
            }

            EditorGUI.EndProperty();

            // 5. 如果找不到组件，在下方给出红色错误提示，防呆设计
            if (showWarning)
            {
                Rect helpBoxRect = new Rect(
                    position.x,
                    fieldRect.yMax + Spacing,
                    position.width,
                    HelpBoxHeight
                );
                EditorGUI.HelpBox(helpBoxRect, $"未找到组件: {fieldInfo.FieldType.Name} ({((AutoGetAttribute)attribute).Scope})", MessageType.Warning);
            }
        }

        private bool IsValidProperty(SerializedProperty property)
        {
            return property.propertyType == SerializedPropertyType.ObjectReference &&
                typeof(Component).IsAssignableFrom(fieldInfo.FieldType);
        }

        private bool NeedsHelpBox(SerializedProperty property)
        {
            if (!IsValidProperty(property))
                return false;

            return !property.serializedObject.isEditingMultipleObjects && property.objectReferenceValue == null;
        }

        public static bool IsInScope(Component target, Component current, AutoGetAttribute attr)
        {
            if (current == null || target == null) return false;

            return attr.Scope switch
            {
                ComponentScope.Self => current.gameObject == target.gameObject,
                // 注：Unity 中 transform.IsChildOf(transform) 对自身也会返回 true
                ComponentScope.InChildren => current.transform.IsChildOf(target.transform),
                ComponentScope.InParent => target.transform.IsChildOf(current.transform),
                _ => false
            };
        }

        public static Component FindComponent(Component target, Type componentType, AutoGetAttribute attr)
        {
            return attr.Scope switch
            {
                ComponentScope.Self => target.GetComponent(componentType),
                ComponentScope.InChildren => target.GetComponentInChildren(componentType, attr.IncludeInactive),
                ComponentScope.InParent => target.GetComponentInParent(componentType, attr.IncludeInactive),
                _ => null
            };
        }
    }

    [InitializeOnLoad]
    public static class AutoGetEditorWatcher
    {
        static AutoGetEditorWatcher()
        {
            ObjectFactory.componentWasAdded += OnComponentAdded;
            Selection.selectionChanged += OnSelectionChanged;
        }

        private static void OnComponentAdded(Component comp)
        {
            if (Application.isPlaying || comp == null) return;

            GameObject go = comp.gameObject;
            EditorApplication.delayCall += () =>
            {
                // 防止挂载组件的同一帧恰好进入运行模式
                if (Application.isPlaying || go == null) return;
                FixSingleGameObject(go);
            };
        }

        private static void OnSelectionChanged()
        {
            if (Application.isPlaying) return;

            foreach (var obj in Selection.gameObjects)
            {
                FixSingleGameObject(obj);
            }
        }

        private static void FixSingleGameObject(GameObject go)
        {
            if (go == null) return;
            bool isAsset = AssetDatabase.Contains(go);
            if (isAsset && !AssetDatabase.GetAssetPath(go).StartsWith("Assets/"))
                return;

            int count = AutoGetComponentBuildProcessor.FixGameObjectHierarchy(go, isAssetOnDisk: isAsset);
            if (count > 0 && isAsset)
            {
                EditorUtility.SetDirty(go);
            }
        }

    }

    public class AutoGetComponentBuildProcessor : IPreprocessBuildWithReport, IProcessSceneWithReport
    {
        public int callbackOrder => 0;

        // 缓存：记录哪些类定义了 [AutoGetComponent] 字段，每次脚本编译后自动重置
        private static Dictionary<Type, List<(FieldInfo field, AutoGetAttribute attr)>> _cachedFieldsMap;

        private static Dictionary<Type, List<(FieldInfo field, AutoGetAttribute attr)>> GetFieldsMap()
        {
            if (_cachedFieldsMap != null) return _cachedFieldsMap;

            _cachedFieldsMap = new Dictionary<Type, List<(FieldInfo, AutoGetAttribute)>>();

            // 核心优化：使用 Unity 原生索引 TypeCache，耗时 < 0.1ms，无 GC
            foreach (FieldInfo field in TypeCache.GetFieldsWithAttribute<AutoGetAttribute>())
            {
                bool isSerialized = (field.IsPublic || field.IsDefined(typeof(SerializeField)))
                    && !field.IsDefined(typeof(NonSerializedAttribute));

                if (field.IsStatic || !isSerialized || !typeof(Component).IsAssignableFrom(field.FieldType))
                    continue;

                var attr = field.GetCustomAttribute<AutoGetAttribute>();
                var declaringType = field.DeclaringType;
                if (declaringType == null) continue;

                if (!_cachedFieldsMap.TryGetValue(declaringType, out var list))
                {
                    list = new List<(FieldInfo, AutoGetAttribute)>();
                    _cachedFieldsMap[declaringType] = list;
                }
                list.Add((field, attr));
            }

            return _cachedFieldsMap;
        }

        public void OnPreprocessBuild(BuildReport report) => FixAllPrefabs();

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            // 如果全工程没有任何脚本用到该特性，0 耗时直接退出
            if (GetFieldsMap().Count == 0) return;

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                FixGameObjectHierarchy(root, isAssetOnDisk: false);
            }
        }

        [MenuItem("Tools/FixAllPrefabs [AutoGetComponent]")]
        public static void FixAllPrefabs()
        {
            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" });
            int fixedCount = 0;

            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;

                int count = FixGameObjectHierarchy(prefab, isAssetOnDisk: true);
                if (count > 0)
                {
                    EditorUtility.SetDirty(prefab);
                    fixedCount += count;
                }
            }

            if (fixedCount > 0)
            {
                AssetDatabase.SaveAssets();
                Debug.Log($"[AutoGetComponent] 自动修复了 {fixedCount} 个 Prefab 字段引用。");
            }
        }

        public static int FixGameObjectHierarchy(GameObject root, bool isAssetOnDisk)
        {
            var map = GetFieldsMap();
            if (map.Count == 0) return 0;

            int fixedCount = 0;

            foreach (var comp in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (comp == null) continue;

                // 沿继承链向上查找是否有缓存的字段（支持父类定义的特性），无任何反射开销
                Type currentType = comp.GetType();
                SerializedObject so = null;

                while (currentType != null && currentType != typeof(MonoBehaviour))
                {
                    if (map.TryGetValue(currentType, out var fieldList))
                    {
                        foreach (var (field, attr) in fieldList)
                        {
                            var current = field.GetValue(comp) as Component;

                            if (!AutoGetComponentDrawer.IsInScope(comp, current, attr))
                            {

                                Component found = AutoGetComponentDrawer.FindComponent(comp, field.FieldType, attr);

                                if (found == null)
                                {
                                    Debug.LogWarning(
                                        $"[AutoGet] 物体 [{comp.gameObject.name}] 上的 {comp.GetType().Name}.{field.Name} 未找到组件: {field.FieldType.Name} ({attr.Scope})",
                                        comp
                                    );
                                }

                                if (found != current)
                                {
                                    so ??= new SerializedObject(comp);
                                    var prop = so.FindProperty(field.Name);
                                    if (prop != null)
                                    {
                                        prop.objectReferenceValue = found;
                                        fixedCount++;
                                    }
                                }
                            }
                        }
                    }
                    currentType = currentType.BaseType;
                }

                if (so != null)
                {
                    so.ApplyModifiedPropertiesWithoutUndo();
                    if (!isAssetOnDisk) EditorUtility.SetDirty(comp);
                }
            }

            return fixedCount;
        }
    }
}