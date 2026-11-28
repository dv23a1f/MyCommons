using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DX.Core.InterfaceReference.Editor
{
    // 第2个参数 true 表示对所有子类（包括各种 InterfaceRef<T>）生效
    [CustomPropertyDrawer(typeof(InterfaceRefBase), true)]
    public class InterfaceRefDrawer : PropertyDrawer
    {
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            Type interfaceType = GetInterfaceType(fieldInfo.FieldType);
            if (interfaceType == null || !interfaceType.IsInterface)
            {
                EditorGUI.LabelField(position, label.text, "泛型参数必须是接口类型");
                return;
            }

            SerializedProperty targetProp = property.FindPropertyRelative("_target");

            EditorGUI.BeginProperty(position, label, property);

            // 在标签后加上接口名提示，例如: Target (IDamageable)
            GUIContent customLabel = new GUIContent($"{label.text} ({interfaceType.Name})", label.tooltip);

            EditorGUI.BeginChangeCheck();
            Object currentObj = targetProp.objectReferenceValue;
            // 绘制一个接收任意 UnityEngine.Object 的拖拽框
            Object newObj = EditorGUI.ObjectField(position, customLabel, currentObj, typeof(Object), true);

            if (EditorGUI.EndChangeCheck())
            {
                targetProp.objectReferenceValue = ValidateAndExtractObject(newObj, interfaceType);
            }

            EditorGUI.EndProperty();
        }

        /// <summary>
        /// 校验拖入的对象是否实现了接口；如果是 GameObject，则自动尝试提取其身上实现了该接口的组件
        /// </summary>
        private Object ValidateAndExtractObject(Object obj, Type interfaceType)
        {
            if (obj == null) return null;

            // 1. 对象本身就是目标接口的实现类（如 ScriptableObject 或直接拖入的 MonoBehaviour）
            if (interfaceType.IsAssignableFrom(obj.GetType()))
            {
                return obj;
            }

            // 2. 如果用户从 Hierarchy 拖了一个 GameObject 进来，自动查找它身上的组件
            if (obj is GameObject go)
            {
                Component component = go.GetComponent(interfaceType);
                if (component != null)
                {
                    return component;
                }
                Debug.LogWarning($"GameObject [{go.name}] 上没有挂载实现 {interfaceType.Name} 接口的组件！");
                return null; // 拒绝赋值（也可以改为返回原值）
            }

            Debug.LogWarning($"[{obj.name}] 没有实现 {interfaceType.Name} 接口！");
            return null;
        }

        /// <summary>
        /// 通过反射获取 InterfaceRef<T> 中的 T（兼容数组和 List）
        /// </summary>
        private static Type GetInterfaceType(Type fieldType)
        {
            if (fieldType.IsArray)
                fieldType = fieldType.GetElementType();
            else if (fieldType.IsGenericType && fieldType.GetGenericTypeDefinition() == typeof(List<>))
                fieldType = fieldType.GetGenericArguments()[0];

            while (fieldType != null)
            {
                if (fieldType.IsGenericType && fieldType.GetGenericTypeDefinition() == typeof(InterfaceRef<>))
                    return fieldType.GetGenericArguments()[0];
                fieldType = fieldType.BaseType;
            }
            return null;
        }
    }
}