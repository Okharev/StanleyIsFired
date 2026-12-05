#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace OfficeDestruction.Editor
{
    [CustomPropertyDrawer(typeof(SubclassSelectorAttribute))]
    public sealed class SubclassSelectorDrawer : PropertyDrawer
    {
        private readonly struct TypeEntry
        {
            public readonly Type Type;
            public readonly string ManagedRefKey;
            public readonly string MenuPath;
            public readonly GUIContent ButtonContent;

            public TypeEntry(Type type, bool stripSuffix)
            {
                Type = type;
                // Matches Unity's SerializedProperty.managedReferenceFullTypename format
                ManagedRefKey = $"{type.Assembly.GetName().Name} {type.FullName.Replace('+', '/')}";

                string rawName = type.Name;
                if (stripSuffix && rawName.Length > 8 && rawName.EndsWith("Reaction", StringComparison.Ordinal))
                    rawName = rawName.Substring(0, rawName.Length - 8);

                string niceName = ObjectNames.NicifyVariableName(rawName);
                MenuPath = niceName;
                ButtonContent = new GUIContent(niceName, type.FullName);
            }
        }

        private sealed class TypeCacheBucket
        {
            public readonly TypeEntry[] Entries;
            public readonly Dictionary<string, GUIContent> KeyToContent;

            public TypeCacheBucket(Type baseType, bool stripSuffix)
            {
                var rawTypes = TypeCache.GetTypesDerivedFrom(baseType);
                var valid = new List<TypeEntry>(rawTypes.Count);

                for (int i = 0; i < rawTypes.Count; i++)
                {
                    Type t = rawTypes[i];
                    if (t.IsAbstract || t.IsInterface || t.IsGenericTypeDefinition) continue;
                    if (typeof(UnityEngine.Object).IsAssignableFrom(t)) continue;
                    if (!t.IsDefined(typeof(SerializableAttribute), inherit: false)) continue;

                    valid.Add(new TypeEntry(t, stripSuffix));
                }

                valid.Sort((a, b) => string.Compare(a.MenuPath, b.MenuPath, StringComparison.Ordinal));

                Entries = valid.ToArray();
                KeyToContent = new Dictionary<string, GUIContent>(Entries.Length);
                for (int i = 0; i < Entries.Length; i++)
                    KeyToContent[Entries[i].ManagedRefKey] = Entries[i].ButtonContent;
            }
        }

        private static readonly Dictionary<(Type, bool), TypeCacheBucket> _buckets = new();
        private static readonly GUIContent _nullContent = new("None (Select Type)");
        private static readonly GUIContent _mixedContent = new("— (Multiple Values)");
        private static readonly GUIContent _spacerLabel = new(" ");

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            float height = EditorGUIUtility.singleLineHeight;

            if (property.propertyType != SerializedPropertyType.ManagedReference)
                return EditorGUI.GetPropertyHeight(property, label, true);

            if (!property.isExpanded || string.IsNullOrEmpty(property.managedReferenceFullTypename))
                return height;

            SerializedProperty iter = property.Copy();
            SerializedProperty end = iter.GetEndProperty();
            if (iter.NextVisible(true))
            {
                do
                {
                    if (SerializedProperty.EqualContents(iter, end)) break;
                    height += EditorGUIUtility.standardVerticalSpacing + EditorGUI.GetPropertyHeight(iter, true);
                }
                while (iter.NextVisible(false));
            }

            return height;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            if (property.propertyType != SerializedPropertyType.ManagedReference)
            {
                EditorGUI.PropertyField(position, property, label, true);
                return;
            }

            Type baseType = ResolveElementType(fieldInfo);
            if (baseType == null)
            {
                EditorGUI.LabelField(position, label.text, "Unsupported [SerializeReference] type.");
                return;
            }

            var attr = (SubclassSelectorAttribute)attribute;
            TypeCacheBucket bucket = GetBucket(baseType, attr.StripCommonSuffix);

            EditorGUI.BeginProperty(position, label, property);

            Rect headerRect = new Rect(position.x, position.y, position.width, EditorGUIUtility.singleLineHeight);
            Rect dropdownRect = EditorGUI.PrefixLabel(headerRect, _spacerLabel);
            Rect labelRect = new Rect(headerRect.x, headerRect.y, Mathf.Max(0f, dropdownRect.x - headerRect.x - 2f), headerRect.height);

            bool hasInstance = !string.IsNullOrEmpty(property.managedReferenceFullTypename);
            bool hasChildren = hasInstance && HasVisibleChildren(property);

            if (hasChildren)
                property.isExpanded = EditorGUI.Foldout(labelRect, property.isExpanded, label, toggleOnLabelClick: true);
            else
                EditorGUI.LabelField(labelRect, label);

            GUIContent buttonLabel = ResolveButtonLabel(property, bucket);
            if (EditorGUI.DropdownButton(dropdownRect, buttonLabel, FocusType.Keyboard))
                ShowTypeMenu(dropdownRect, property, bucket);

            if (hasChildren && property.isExpanded)
            {
                EditorGUI.indentLevel++;
                float y = headerRect.yMax + EditorGUIUtility.standardVerticalSpacing;

                SerializedProperty iter = property.Copy();
                SerializedProperty end = iter.GetEndProperty();
                if (iter.NextVisible(true))
                {
                    do
                    {
                        if (SerializedProperty.EqualContents(iter, end)) break;

                        float childHeight = EditorGUI.GetPropertyHeight(iter, true);
                        Rect childRect = new Rect(position.x, y, position.width, childHeight);
                        EditorGUI.PropertyField(childRect, iter, true);
                        y += childHeight + EditorGUIUtility.standardVerticalSpacing;
                    }
                    while (iter.NextVisible(false));
                }

                EditorGUI.indentLevel--;
            }

            EditorGUI.EndProperty();
        }

        private static GUIContent ResolveButtonLabel(SerializedProperty property, TypeCacheBucket bucket)
        {
            if (property.hasMultipleDifferentValues)
                return _mixedContent;

            string key = property.managedReferenceFullTypename;
            if (string.IsNullOrEmpty(key))
                return _nullContent;

            if (bucket.KeyToContent.TryGetValue(key, out GUIContent cached))
                return cached;

            int dot = key.LastIndexOf('.');
            return new GUIContent(dot >= 0 ? key.Substring(dot + 1) : key);
        }

        private static void ShowTypeMenu(Rect activatorRect, SerializedProperty property, TypeCacheBucket bucket)
        {
            SerializedObject targetSerializedObj = property.serializedObject;
            string propertyPath = property.propertyPath;
            string currentKey = property.managedReferenceFullTypename;

            var menu = new GenericMenu();

            menu.AddItem(
                new GUIContent("None (Null)"),
                string.IsNullOrEmpty(currentKey),
                () => AssignManagedReference(targetSerializedObj, propertyPath, null));

            if (bucket.Entries.Length > 0)
                menu.AddSeparator(string.Empty);

            for (int i = 0; i < bucket.Entries.Length; i++)
            {
                TypeEntry entry = bucket.Entries[i];
                bool isCurrent = string.Equals(currentKey, entry.ManagedRefKey, StringComparison.Ordinal);
                Type capturedType = entry.Type;

                menu.AddItem(
                    new GUIContent(entry.MenuPath),
                    isCurrent,
                    () => AssignManagedReference(targetSerializedObj, propertyPath, capturedType));
            }

            menu.DropDown(activatorRect);
        }

        private static void AssignManagedReference(SerializedObject so, string propertyPath, Type type)
        {
            if (so == null || so.targetObject == null) return;

            so.Update();
            SerializedProperty prop = so.FindProperty(propertyPath);
            if (prop == null) return;

            Undo.RecordObjects(so.targetObjects, type != null ? $"Set {type.Name}" : "Clear Managed Reference");

            prop.managedReferenceValue = type != null ? Activator.CreateInstance(type) : null;
            prop.isExpanded = type != null;

            so.ApplyModifiedProperties();
        }

        private static bool HasVisibleChildren(SerializedProperty property)
        {
            SerializedProperty iter = property.Copy();
            SerializedProperty end = iter.GetEndProperty();
            return iter.NextVisible(true) && !SerializedProperty.EqualContents(iter, end);
        }

        private static TypeCacheBucket GetBucket(Type baseType, bool stripSuffix)
        {
            var key = (baseType, stripSuffix);
            if (!_buckets.TryGetValue(key, out TypeCacheBucket bucket))
            {
                bucket = new TypeCacheBucket(baseType, stripSuffix);
                _buckets[key] = bucket;
            }
            return bucket;
        }

        private static Type ResolveElementType(FieldInfo field)
        {
            if (field == null) return null;
            Type t = field.FieldType;

            if (t.IsArray)
                return t.GetElementType();

            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
                return t.GetGenericArguments()[0];

            return t;
        }
    }
}
#endif