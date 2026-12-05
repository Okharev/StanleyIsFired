using TimTest.FractureSystem;
using UnityEditor;
using UnityEngine;

namespace TimTest
{
    [CustomPropertyDrawer(typeof(SubmeshMaskAttribute))]
    public sealed class SubmeshMaskDrawer : PropertyDrawer
    {
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            if (property.propertyType != SerializedPropertyType.Integer)
            {
                EditorGUI.PropertyField(position, property, label);
                return;
            }

            SubmeshMaskAttribute attr = (SubmeshMaskAttribute)attribute;
            ResolveMeshComponents(property, attr, out MeshFilter mf, out MeshRenderer mr);

            if (mf == null || mf.sharedMesh == null)
            {
                EditorGUI.BeginProperty(position, label, property);
                property.intValue = EditorGUI.IntField(position, label, property.intValue);
                EditorGUI.EndProperty();
                return;
            }

            int submeshCount = Mathf.Clamp(mf.sharedMesh.subMeshCount, 1, 32);
            Material[] mats = mr != null ? mr.sharedMaterials : null;
            string[] options = new string[submeshCount];

            for (int i = 0; i < submeshCount; i++)
            {
                string matName = (mats != null && i < mats.Length && mats[i] != null)
                    ? mats[i].name
                    : "No Material";
                options[i] = $"[{i}] {matName}";
            }

            EditorGUI.BeginProperty(position, label, property);
            EditorGUI.BeginChangeCheck();
            int newMask = EditorGUI.MaskField(position, label, property.intValue, options);
            if (EditorGUI.EndChangeCheck())
                property.intValue = newMask;
            EditorGUI.EndProperty();
        }

        private static void ResolveMeshComponents(
            SerializedProperty property,
            SubmeshMaskAttribute attr,
            out MeshFilter mf,
            out MeshRenderer mr)
        {
            mf = null;
            mr = null;

            if (!string.IsNullOrEmpty(attr.MeshFilterField))
            {
                string parentPath = GetParentPropertyPath(property.propertyPath);
                SerializedProperty mfProp = FindSibling(property.serializedObject, parentPath, attr.MeshFilterField);
                if (mfProp != null) mf = mfProp.objectReferenceValue as MeshFilter;

                if (!string.IsNullOrEmpty(attr.RendererField))
                {
                    SerializedProperty mrProp = FindSibling(property.serializedObject, parentPath, attr.RendererField);
                    if (mrProp != null) mr = mrProp.objectReferenceValue as MeshRenderer;
                }
                return;
            }

            if (property.serializedObject.targetObject is Component comp)
            {
                mf = comp.GetComponent<MeshFilter>();
                mr = comp.GetComponent<MeshRenderer>();
            }
        }

        private static string GetParentPropertyPath(string path)
        {
            int lastDot = path.LastIndexOf('.');
            return lastDot > 0 ? path.Substring(0, lastDot) : string.Empty;
        }

        private static SerializedProperty FindSibling(SerializedObject so, string parentPath, string fieldName)
        {
            string fullPath = string.IsNullOrEmpty(parentPath) ? fieldName : $"{parentPath}.{fieldName}";
            return so.FindProperty(fullPath);
        }
    }
}