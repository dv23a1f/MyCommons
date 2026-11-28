using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DX.Core.InterfaceReference
{
    // 非泛型基类，用于兼容全版本 Unity 的 CustomPropertyDrawer
    [Serializable]
    public abstract class InterfaceRefBase
    {
        [SerializeField] protected Object _target;
        public Object UnderlyingObject => _target;
    }

    [Serializable]
    public class InterfaceRef<T> : InterfaceRefBase where T : class
    {
        public T Value
        {
            get
            {
                // 必须先用 UnityEngine.Object 的重载 != null 判空，
                if (_target == null) return null;
                return _target as T;
            }
            set
            {
                if (value == null)
                {
                    _target = null;
                    return;
                }

                if (value is Object obj)
                {
                    _target = obj;
                }
                else
                {
                    Debug.LogError($"{value.GetType().Name} 不是 UnityEngine.Object，无法被 InterfaceRef 序列化。");
                }
            }
        }

    }
}