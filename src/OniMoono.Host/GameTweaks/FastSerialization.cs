using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using OniMoono.Engine;
using OniMoono.Tweaks;

namespace OniMoono.Host.GameTweaks
{
    /// Game tweak `fast-serialization`: the game's serializer (KSerialization) writes
    /// each object through its SerializationTemplate, reading every field with FieldInfo.GetValue.
    /// That boxes every number and struct it saves; in a large colony the boxing alone was 1.3 s
    /// of a 3.5 s save, the main-thread pause of every autosave.
    ///
    /// This compiles each template's field list once into a writer that reads the fields typed and
    /// writes plain values (integers, floats, booleans, int enums, Vector2I, Vector2, Vector3,
    /// colors) with the same BinaryWriter calls the game's Helper.WriteValue makes for them;
    /// every other field is boxed and handed to Helper.WriteValue as before. The callbacks, the
    /// properties, the custom serializer and the error reporting are the template's own, in its
    /// order. The bytes written are the game's (checked: SaveTest).
    ///
    /// A field can have a writer of its own (UseFieldWriter): OniMoono.GameTweaks registers typed
    /// ones for ReportManager's report history (ReportEntries), in place of Helper.WriteValue's
    /// walk over its lists.
    [GameMember(GameUse.Uses, "System.Void Debug::LogError(System.Object)")]
    [GameMember(GameUse.Mirrors, "System.Void KSerialization.Helper::WriteValue(System.IO.BinaryWriter,KSerialization.TypeInfo,System.Object)", "2ae90126aff89120 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "dd15fef912b3eb70 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "System.Void KSerialization.Helper::WriteListPOD(System.IO.BinaryWriter,KSerialization.TypeInfo,System.Collections.ICollection)", "124ca60df617b8ba linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612", "c9958b4fd0354700 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Uses, "System.Void KSerialization.IOHelper::WriteSingleFast(System.IO.BinaryWriter,System.Single)")]
    [GameMember(GameUse.Uses, "System.Reflection.FieldInfo KSerialization.SerializationTemplate/SerializationField::field")]
    [GameMember(GameUse.Uses, "KSerialization.TypeInfo KSerialization.SerializationTemplate/SerializationField::typeInfo")]
    [GameMember(GameUse.Uses, "KSerialization.TypeInfo[] KSerialization.TypeInfo::subTypes")]
    [GameMember(GameUse.Uses, "System.Reflection.PropertyInfo KSerialization.SerializationTemplate/SerializationProperty::property")]
    [GameMember(GameUse.Uses, "KSerialization.TypeInfo KSerialization.SerializationTemplate/SerializationProperty::typeInfo")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void KSerialization.SerializationTemplate::SerializeData(System.Object,System.IO.BinaryWriter)", "e283fa414b66f4a2 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "9678fe80f01a053c linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Uses, "System.Reflection.MethodInfo KSerialization.SerializationTemplate::customSerialize")]
    [GameMember(GameUse.Uses, "System.Reflection.MethodInfo KSerialization.SerializationTemplate::onSerialized")]
    [GameMember(GameUse.Uses, "System.Reflection.MethodInfo KSerialization.SerializationTemplate::onSerializing")]
    [GameMember(GameUse.Uses, "System.Collections.Generic.List`1<KSerialization.SerializationTemplate/SerializationField> KSerialization.SerializationTemplate::serializableFields")]
    [GameMember(GameUse.Uses, "System.Collections.Generic.List`1<KSerialization.SerializationTemplate/SerializationProperty> KSerialization.SerializationTemplate::serializableProperties")]
    [GameMember(GameUse.Uses, "System.Type KSerialization.SerializationTemplate::serializableType")]
    [GameMember(GameUse.Uses, "KSerialization.SerializationTypeInfo KSerialization.TypeInfo::info")]
    internal static class FastSerialization
    {
        public const string Name = GameTweakNames.FastSerialization;

        /// Test runs only: off restores the game's path at run time (for comparing saves).
        public static bool Enabled = true;

        /// Test runs only (TimelapseTimingTestMod's same-frame saves): true writes the
        /// properties and the lists of numbers through the game's code, as before.
        public static bool BypassGarbage = false;

        static Type templateType = null!, helperType = null!, ioHelperType = null!, typeInfoType = null!;
        static FieldInfo fieldsField = null!, propertiesField = null!, onSerializingField = null!, onSerializedField = null!, customSerializeField = null!, serializableTypeField = null!;
        static FieldInfo fieldInfoOfEntry = null!, typeInfoOfEntry = null!, propertyOfEntry = null!, typeInfoOfPropertyEntry = null!, infoOfTypeInfo = null!;
        static MethodInfo writeValue = null!, writeSingleFast = null!, gameLogError = null!;
        static FieldInfo subTypesOfTypeInfo = null!;
        static Action<BinaryWriter, float> writeSingle = null!;

        sealed class Plan
        {
            public Action<object, BinaryWriter> Fields = null!;
            public (PropertyInfo Property, object TypeInfo)[] Properties = [];
            /// The properties read typed and written as Fields are, or null where one can't be
            /// compiled (an indexer, no getter): then the loop over Properties.
            public Action<object, BinaryWriter>? PropertiesWriter;
            public MethodInfo? OnSerializing, OnSerialized, CustomSerialize;
            public string TypeName = "";
            /// The game's method writes this template's objects (GameWrites).
            public bool Game;
        }

        static readonly ConditionalWeakTable<object, Plan> plans = new();

        /// Fields written by a method of their own, `static void (BinaryWriter, KSerialization.TypeInfo,
        /// object value)` as Helper.WriteValue is, which must write WriteValue's bytes.
        static readonly Dictionary<FieldInfo, MethodInfo> fieldWriters = new();

        /// OniMoono.GameTweaks' typed writers (by reflection: it has no reference to the host).
        /// A type's next plan is compiled with it.
        public static void UseFieldWriter(FieldInfo field, MethodInfo writer)
        {
            lock (fieldWriters) fieldWriters[field] = writer;
        }

        public static void Install(Harmony harmony)
        {
            templateType = AccessTools.TypeByName("KSerialization.SerializationTemplate");
            helperType = AccessTools.TypeByName("KSerialization.Helper");
            ioHelperType = AccessTools.TypeByName("KSerialization.IOHelper");
            typeInfoType = AccessTools.TypeByName("KSerialization.TypeInfo");
            fieldsField = AccessTools.Field(templateType, "serializableFields");
            propertiesField = AccessTools.Field(templateType, "serializableProperties");
            onSerializingField = AccessTools.Field(templateType, "onSerializing");
            onSerializedField = AccessTools.Field(templateType, "onSerialized");
            customSerializeField = AccessTools.Field(templateType, "customSerialize");
            serializableTypeField = AccessTools.Field(templateType, "serializableType");
            var fieldEntry = AccessTools.Inner(templateType, "SerializationField");
            var propertyEntry = AccessTools.Inner(templateType, "SerializationProperty");
            fieldInfoOfEntry = AccessTools.Field(fieldEntry, "field");
            typeInfoOfEntry = AccessTools.Field(fieldEntry, "typeInfo");
            propertyOfEntry = AccessTools.Field(propertyEntry, "property");
            typeInfoOfPropertyEntry = AccessTools.Field(propertyEntry, "typeInfo");
            infoOfTypeInfo = AccessTools.Field(typeInfoType, "info");
            subTypesOfTypeInfo = AccessTools.Field(typeInfoType, "subTypes");
            writeValue = AccessTools.Method(helperType, "WriteValue", [typeof(BinaryWriter), typeInfoType, typeof(object)]);
            writeSingleFast = AccessTools.Method(ioHelperType, "WriteSingleFast", [typeof(BinaryWriter), typeof(float)]);
            // The game's Debug (not UnityEngine's), as the template reports.
            gameLogError = AccessTools.Method(AccessTools.TypeByName("Debug"), "LogError", [typeof(object)]);
            // Every member read here must exist: a renamed one stops the start-up rather than the
            // first save.
            (string Name, object? Member)[] members = [("SerializationTemplate.serializableFields", fieldsField),
                ("SerializationTemplate.serializableProperties", propertiesField), ("SerializationTemplate.onSerializing", onSerializingField),
                ("SerializationTemplate.onSerialized", onSerializedField), ("SerializationTemplate.customSerialize", customSerializeField),
                ("SerializationTemplate.serializableType", serializableTypeField), ("SerializationField.field", fieldInfoOfEntry),
                ("SerializationField.typeInfo", typeInfoOfEntry), ("SerializationProperty.property", propertyOfEntry),
                ("SerializationProperty.typeInfo", typeInfoOfPropertyEntry), ("TypeInfo.info", infoOfTypeInfo),
                ("Helper.WriteValue", writeValue), ("IOHelper.WriteSingleFast", writeSingleFast), ("Debug.LogError", gameLogError),
                ("TypeInfo.subTypes", subTypesOfTypeInfo)];
            foreach (var (member, found) in members)
                if (found == null) throw new MissingMemberException($"{Name}: the game has no {member}");
            writeSingle = (Action<BinaryWriter, float>)writeSingleFast.CreateDelegate(typeof(Action<BinaryWriter, float>));
            serializeData = AccessTools.Method(templateType, "SerializeData", [typeof(object), typeof(BinaryWriter)]);
            // Last: the mods' prefixes come first, as they come before the game's code (one that
            // hides a value from the save); after one that writes the object itself, returning
            // false, Harmony doesn't call this one.
            harmony.Patch(serializeData, prefix: new HarmonyMethod(typeof(FastSerialization), nameof(SerializeData)) { priority = Priority.Last });
        }

        static MethodInfo serializeData = null!;
        static long patchesChecked;
        static bool gameWrites;

        /// The mods' patches a compiled writer would pass by: a transpiler of SerializeData (or
        /// one inside it), and any patch of Helper.WriteValue, which plain fields skip. Asked
        /// again a second after the last answer: once a save, whose templates are new.
        static bool GameWrites()
        {
            long now = Environment.TickCount64;
            if (patchesChecked != 0 && now - patchesChecked < 1000) return gameWrites;
            patchesChecked = now;
            // (Not ours: ModOverlapsCore.IsOurs, which the host can't reference.)
            static bool Foreign(IReadOnlyList<Patch> patches)
            {
                for (int i = 0; i < patches.Count; i++)
                    if (patches[i].owner?.StartsWith("OniMoono.", StringComparison.Ordinal) == false) return true;
                return false;
            }
            var body = Harmony.GetPatchInfo(serializeData);
            var value = Harmony.GetPatchInfo(writeValue);
            bool found = body != null && (Foreign(body.Transpilers) || Foreign(body.InnerPrefixes) || Foreign(body.InnerPostfixes))
                || value != null && (Foreign(value.Prefixes) || Foreign(value.Postfixes) || Foreign(value.Transpilers) || Foreign(value.Finalizers)
                    || Foreign(value.InnerPrefixes) || Foreign(value.InnerPostfixes));
            if (found != gameWrites) EngineLog.Engine($"{Name}: {(found ? "steps aside, a mod patches how values are saved" : "on again")}");
            return gameWrites = found;
        }

        /// SerializationTemplate.SerializeData(object, BinaryWriter), in the template's order.
        static bool SerializeData(object __instance, object obj, BinaryWriter writer)
        {
            if (!Enabled) return true;
            var plan = plans.GetValue(__instance, MakePlan);
            if (plan.Game) return true;
            plan.OnSerializing?.Invoke(obj, null);
            plan.Fields(obj, writer);
            if (plan.PropertiesWriter != null && !BypassGarbage) plan.PropertiesWriter(obj, writer);
            else foreach (var (property, typeInfo) in plan.Properties)
            {
                try
                {
                    var value = property.GetValue(obj, null);
                    writeValue.Invoke(null, [writer, typeInfo, value]);
                }
                catch (Exception e)
                {
                    throw Failure("property", property.Name, plan.TypeName, e is TargetInvocationException { InnerException: { } inner } ? inner : e);
                }
            }
            plan.CustomSerialize?.Invoke(obj, [writer]);
            plan.OnSerialized?.Invoke(obj, null);
            return false;
        }

        /// The template's own report: logged, then thrown with the cause inside.
        static ArgumentException Failure(string kind, string member, string typeName, Exception cause)
        {
            string text = $"Error occurred while serializing {kind} {member} on template {typeName}";
            gameLogError.Invoke(null, [text]);
            return new ArgumentException(text, cause);
        }

        /// A type's compiled field writer and what it was compiled from. The game makes every
        /// template anew for each save (Manager.Clear), from the type alone, so the next save's
        /// template of a type has the same fields: its writer is kept instead of compiled again,
        /// 700 or so a save on a large colony.
        sealed class Compiled
        {
            public FieldInfo[] Fields = [];
            public object[] TypeInfos = [];
            public MethodInfo?[] Writers = [];
            public Action<object, BinaryWriter> Write = null!;
        }

        static readonly Dictionary<Type, Compiled> compiled = new();

        [RunsRarely("once for each saved type")]
        static Plan MakePlan(object template)
        {
            if (GameWrites()) return new Plan { Game = true };
            var type = (Type)serializableTypeField.GetValue(template)!;
            var properties = new List<(PropertyInfo, object)>();
            foreach (var entry in (IEnumerable)propertiesField.GetValue(template)!)
                properties.Add(((PropertyInfo)propertyOfEntry.GetValue(entry)!, typeInfoOfPropertyEntry.GetValue(entry)!));
            return new Plan
            {
                Fields = FieldsWriter(type, (IEnumerable)fieldsField.GetValue(template)!),
                Properties = properties.ToArray(),
                PropertiesWriter = PropertiesWriter(type, properties),
                OnSerializing = (MethodInfo?)onSerializingField.GetValue(template),
                OnSerialized = (MethodInfo?)onSerializedField.GetValue(template),
                CustomSerialize = (MethodInfo?)customSerializeField.GetValue(template),
                TypeName = type.Name,
            };
        }

        /// The writer for a template's fields: the one kept for its type when this template has
        /// the same fields in the same order, each with an equal type info (TypeInfo.Equals
        /// compares the kinds all the way down: they differ after an old save's load masks them,
        /// Helper.SetTypeInfoMask) and the same writer of its own; else a new one.
        [RunsRarely("once for each saved type")]
        static Action<object, BinaryWriter> FieldsWriter(Type type, IEnumerable entries)
        {
            var fields = new List<FieldInfo>();
            var typeInfos = new List<object>();
            var writers = new List<MethodInfo?>();
            foreach (var entry in entries)
            {
                var field = (FieldInfo)fieldInfoOfEntry.GetValue(entry)!;
                fields.Add(field);
                typeInfos.Add(typeInfoOfEntry.GetValue(entry)!);
                MethodInfo? own;
                lock (fieldWriters) fieldWriters.TryGetValue(field, out own);
                writers.Add(own);
            }
            lock (compiled)
            {
                if (compiled.TryGetValue(type, out var kept) && Same(kept, fields, typeInfos, writers)) return kept.Write;
                kept = new Compiled { Fields = fields.ToArray(), TypeInfos = typeInfos.ToArray(), Writers = writers.ToArray() };
                kept.Write = CompileFields(type, kept.Fields, kept.TypeInfos, kept.Writers);
                compiled[type] = kept;
                return kept.Write;
            }
        }

        static bool Same(Compiled kept, List<FieldInfo> fields, List<object> typeInfos, List<MethodInfo?> writers)
        {
            if (kept.Fields.Length != fields.Count) return false;
            for (int i = 0; i < fields.Count; i++)
                if (kept.Fields[i] != fields[i] || kept.Writers[i] != writers[i] || !kept.TypeInfos[i].Equals(typeInfos[i])) return false;
            return true;
        }

        static Action<object, BinaryWriter> CompileFields(Type type, FieldInfo[] fields, object[] typeInfos, MethodInfo?[] writers)
        {
            var objArg = Expression.Parameter(typeof(object), "obj");
            var writerArg = Expression.Parameter(typeof(BinaryWriter), "writer");
            // The object as its type: a struct is read in its box, not copied.
            var target = type.IsValueType ? (Expression)Expression.Unbox(objArg, type) : Expression.Convert(objArg, type);
            var body = new List<Expression>();
            ParameterExpression? local = null;
            if (!type.IsValueType)
            {
                local = Expression.Variable(type, "self");
                body.Add(Expression.Assign(local, target));
            }
            Expression Self() => type.IsValueType ? target : local!;
            var failure = typeof(FastSerialization).GetMethod(nameof(Failure), BindingFlags.Static | BindingFlags.NonPublic)!;
            for (int i = 0; i < fields.Length; i++)
            {
                var field = fields[i];
                var typeInfo = typeInfos[i];
                int kind = Convert.ToInt32(infoOfTypeInfo.GetValue(typeInfo)) & 63;
                var read = Expression.Field(field.IsStatic ? null : Self(), field);
                var write = PlainWrite(kind, typeInfo, field.FieldType, read, writerArg)
                            ?? Expression.Call(writers[i] ?? writeValue, writerArg, Expression.Constant(typeInfo, typeInfoType), Expression.Convert(read, typeof(object)));
                var caught = Expression.Parameter(typeof(Exception), "e");
                body.Add(Expression.TryCatch(Expression.Block(typeof(void), write),
                    Expression.Catch(caught, Expression.Throw(Expression.Call(failure, Expression.Constant("field"), Expression.Constant(field.Name), Expression.Constant(type.Name), caught)))));
            }
            if (body.Count == 0) body.Add(Expression.Empty());
            var block = local == null ? Expression.Block(body) : Expression.Block([local], body);
            return Expression.Lambda<Action<object, BinaryWriter>>(block, objArg, writerArg).Compile();
        }

        /// The writer for a template's properties, kept per type as the fields' are: each read
        /// through its getter, typed, and written by PlainWrite or Helper.WriteValue directly (no
        /// PropertyInfo.GetValue box, no Invoke argument array), in the template's order, each
        /// failure reported as the template reports it. Null when there are none, or one is an
        /// indexer or has no getter (the reflection loop then reports what the game would).
        [RunsRarely("once for each saved type")]
        static Action<object, BinaryWriter>? PropertiesWriter(Type type, List<(PropertyInfo Property, object TypeInfo)> properties)
        {
            if (properties.Count == 0) return null;
            foreach (var (property, _) in properties)
                if (property.GetIndexParameters().Length != 0 || property.GetGetMethod(true) == null) return null;
            lock (compiledProperties)
            {
                if (compiledProperties.TryGetValue(type, out var kept) && SameProperties(kept, properties)) return kept.Write;
                kept = new CompiledProperties { Properties = properties.Select(p => p.Property).ToArray(), TypeInfos = properties.Select(p => p.TypeInfo).ToArray() };
                kept.Write = CompileProperties(type, kept.Properties, kept.TypeInfos);
                compiledProperties[type] = kept;
                return kept.Write;
            }
        }

        sealed class CompiledProperties
        {
            public PropertyInfo[] Properties = [];
            public object[] TypeInfos = [];
            public Action<object, BinaryWriter> Write = null!;
        }

        static readonly Dictionary<Type, CompiledProperties> compiledProperties = new();

        static bool SameProperties(CompiledProperties kept, List<(PropertyInfo Property, object TypeInfo)> properties)
        {
            if (kept.Properties.Length != properties.Count) return false;
            for (int i = 0; i < properties.Count; i++)
                if (kept.Properties[i] != properties[i].Property || !kept.TypeInfos[i].Equals(properties[i].TypeInfo)) return false;
            return true;
        }

        static Action<object, BinaryWriter> CompileProperties(Type type, PropertyInfo[] properties, object[] typeInfos)
        {
            var objArg = Expression.Parameter(typeof(object), "obj");
            var writerArg = Expression.Parameter(typeof(BinaryWriter), "writer");
            var target = type.IsValueType ? (Expression)Expression.Unbox(objArg, type) : Expression.Convert(objArg, type);
            var body = new List<Expression>();
            ParameterExpression? local = null;
            if (!type.IsValueType)
            {
                local = Expression.Variable(type, "self");
                body.Add(Expression.Assign(local, target));
            }
            Expression Self() => type.IsValueType ? target : local!;
            var failure = typeof(FastSerialization).GetMethod(nameof(Failure), BindingFlags.Static | BindingFlags.NonPublic)!;
            for (int i = 0; i < properties.Length; i++)
            {
                var property = properties[i];
                var typeInfo = typeInfos[i];
                int kind = Convert.ToInt32(infoOfTypeInfo.GetValue(typeInfo)) & 63;
                var getter = property.GetGetMethod(true)!;
                // Read once into a local: a getter runs once, as GetValue runs it.
                var value = Expression.Variable(property.PropertyType, "value");
                var read = Expression.Assign(value, Expression.Call(getter.IsStatic ? null : Self(), getter));
                var write = PlainWrite(kind, typeInfo, property.PropertyType, value, writerArg)
                            ?? Expression.Call(writeValue, writerArg, Expression.Constant(typeInfo, typeInfoType), Expression.Convert(value, typeof(object)));
                var caught = Expression.Parameter(typeof(Exception), "e");
                body.Add(Expression.TryCatch(Expression.Block(typeof(void), [value], read, write),
                    Expression.Catch(caught, Expression.Throw(Expression.Call(failure, Expression.Constant("property"), Expression.Constant(property.Name), Expression.Constant(type.Name), caught)))));
            }
            var block = local == null ? Expression.Block(body) : Expression.Block([local], body);
            return Expression.Lambda<Action<object, BinaryWriter>>(block, objArg, writerArg).Compile();
        }

        /// What Helper.WriteValue writes for a plain value of this kind, read typed; null when the
        /// field is not one the direct path covers exactly (then WriteValue writes it).
        [MirrorsGame("System.Void KSerialization.Helper::WriteValue(System.IO.BinaryWriter,KSerialization.TypeInfo,System.Object)")]
        static Expression? PlainWrite(int kind, object typeInfo, Type fieldType, Expression value, Expression writer)
        {
            Expression Write(Type parameter, Expression v) => Expression.Call(writer, typeof(BinaryWriter).GetMethod(nameof(BinaryWriter.Write), [parameter])!, v);
            Expression Single(Expression v) => Expression.Call(writeSingleFast, writer, v);
            Expression Member(Expression v, string name) => Expression.Field(v, name);
            switch (kind)
            {
                case 1 when fieldType == typeof(sbyte): return Write(typeof(sbyte), value);
                case 2 when fieldType == typeof(byte): return Write(typeof(byte), value);
                case 3 when fieldType == typeof(bool): return Write(typeof(byte), Expression.Condition(value, Expression.Constant((byte)1), Expression.Constant((byte)0)));
                case 4 when fieldType == typeof(short): return Write(typeof(short), value);
                case 5 when fieldType == typeof(ushort): return Write(typeof(ushort), value);
                case 6 when fieldType == typeof(int): return Write(typeof(int), value);
                case 7 when fieldType == typeof(uint): return Write(typeof(uint), value);
                case 8 when fieldType == typeof(long): return Write(typeof(long), value);
                case 9 when fieldType == typeof(ulong): return Write(typeof(ulong), value);
                case 10 when fieldType == typeof(float): return Single(value);
                case 11 when fieldType == typeof(double): return Write(typeof(double), value);
                // (int)value unboxes only an int-based enum.
                case 13 when fieldType.IsEnum && Enum.GetUnderlyingType(fieldType) == typeof(int): return Write(typeof(int), Expression.Convert(value, typeof(int)));
                case 14 when fieldType.FullName == "Vector2I":
                    return Expression.Block(Write(typeof(int), Member(value, "x")), Write(typeof(int), Member(value, "y")));
                case 15 when fieldType == typeof(UnityEngine.Vector2):
                    return Expression.Block(Single(Member(value, "x")), Single(Member(value, "y")));
                case 16 when fieldType == typeof(UnityEngine.Vector3):
                    return Expression.Block(Single(Member(value, "x")), Single(Member(value, "y")), Single(Member(value, "z")));
                case 23 when fieldType == typeof(UnityEngine.Color):
                {
                    Expression Channel(string c) => Write(typeof(byte), Expression.Convert(Expression.Multiply(Member(value, c), Expression.Constant(255f)), typeof(byte)));
                    return Expression.Block(Channel("r"), Channel("g"), Channel("b"), Channel("a"));
                }
                // A List<T> of numbers: WriteValue's List case with WriteListPOD's element writes,
                // which box every element (foreach over ICollection). Only for an element type info
                // that is exactly the number's (WriteListPOD switches on the whole value).
                case 20 when fieldType.IsGenericType && fieldType.GetGenericTypeDefinition() == typeof(List<>)
                             && PodInfo(fieldType.GetGenericArguments()[0]) is int pod && ElementInfo(typeInfo) == pod:
                    return Expression.Call(typeof(FastSerialization).GetMethod(nameof(WriteNumberList), BindingFlags.Static | BindingFlags.NonPublic)!
                        .MakeGenericMethod(fieldType.GetGenericArguments()[0]), writer, value, Expression.Constant(typeInfo, typeof(object)));
                default: return null;
            }
        }

        /// SerializationTypeInfo of a number type that Helper.IsPOD accepts, or null.
        static int? PodInfo(Type t) =>
            t == typeof(sbyte) ? 1 : t == typeof(byte) ? 2 : t == typeof(short) ? 4 : t == typeof(ushort) ? 5 : t == typeof(int) ? 6 : t == typeof(uint) ? 7
            : t == typeof(long) ? 8 : t == typeof(ulong) ? 9 : t == typeof(float) ? 10 : t == typeof(double) ? 11 : null;

        /// TypeInfo.subTypes[0].info, whole (flags included), or -1.
        static int ElementInfo(object typeInfo)
        {
            if (subTypesOfTypeInfo.GetValue(typeInfo) is not Array { Length: > 0 } subTypes || subTypes.GetValue(0) is not { } element) return -1;
            return Convert.ToInt32(infoOfTypeInfo.GetValue(element));
        }

        /// Helper.WriteValue's List case for a List<T> of numbers (T one of PodInfo's), with
        /// WriteListPOD's writes, element by element, unboxed: the same bytes.
        [MirrorsGame("System.Void KSerialization.Helper::WriteValue(System.IO.BinaryWriter,KSerialization.TypeInfo,System.Object)")]
        [MirrorsGame("System.Void KSerialization.Helper::WriteListPOD(System.IO.BinaryWriter,KSerialization.TypeInfo,System.Collections.ICollection)")]
        static void WriteNumberList<T>(BinaryWriter writer, List<T>? list, object typeInfo) where T : unmanaged
        {
            if (BypassGarbage)
            {
                writeValue.Invoke(null, [writer, typeInfo, list]);
                return;
            }
            if (list == null)
            {
                writer.Write(0);
                writer.Write(-1);
                return;
            }
            long position = writer.BaseStream.Position;
            writer.Write(0);
            writer.Write(list.Count);
            long position2 = writer.BaseStream.Position;
            foreach (T item in list)
            {
                T v = item;
                if (typeof(T) == typeof(byte)) writer.Write(Unsafe.As<T, byte>(ref v));
                else if (typeof(T) == typeof(double)) writer.Write(Unsafe.As<T, double>(ref v));
                else if (typeof(T) == typeof(short)) writer.Write(Unsafe.As<T, short>(ref v));
                else if (typeof(T) == typeof(int)) writer.Write(Unsafe.As<T, int>(ref v));
                else if (typeof(T) == typeof(long)) writer.Write(Unsafe.As<T, long>(ref v));
                else if (typeof(T) == typeof(sbyte)) writer.Write(Unsafe.As<T, sbyte>(ref v));
                else if (typeof(T) == typeof(float)) writeSingle(writer, Unsafe.As<T, float>(ref v));
                else if (typeof(T) == typeof(ushort)) writer.Write(Unsafe.As<T, ushort>(ref v));
                else if (typeof(T) == typeof(uint)) writer.Write(Unsafe.As<T, uint>(ref v));
                else if (typeof(T) == typeof(ulong)) writer.Write(Unsafe.As<T, ulong>(ref v));
            }
            long position3 = writer.BaseStream.Position;
            long num = position3 - position2;
            writer.BaseStream.Position = position;
            writer.Write((int)num);
            writer.BaseStream.Position = position3;
        }
    }
}
