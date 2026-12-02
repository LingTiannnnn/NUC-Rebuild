using System;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal sealed class FanCurveSpec
{
    public string TableType { get; set; }
    public int ExpectedSites { get; set; }
    public string HelperType { get; set; }
    public string RegistryKey { get; set; }
    public string RegistryValue { get; set; }
}

// Fourth patch kind: per-mode fan curves. The WCF curve setters dereference AC/DC tables the
// vendor never assigns, so the only reachable push path is the apply method's
// SetEcRamFanModeAsync(Default_Curve_Table.<mode>_table) call. The injected call replaces the
// argument with a clone built from the registry blob; the original default table stays pristine,
// which keeps RestoreFanCurve and the safety baseline intact. Whisper's call site uses a
// different field and a different method, so it is not part of this pass.
internal static class FanCurvePatch
{
    private const string PerformanceField = "performance_table";
    private const string StandardField = "standard_table";
    private const string QuietField = "quiet_table";
    private const string ApplyMethod = "SetEcRamFanModeAsync";

    // 1 version + 1 mask + 6 tables * 16 rows * {up, down, duty}
    private const int BlobLength = 290;

    public static bool Apply(ModuleDefinition mod, FanCurveSpec spec, out int sites, out string error)
    {
        sites = 0;
        error = null;

        if (spec == null)
        {
            error = "spec has no FanCurve section";
            return false;
        }
        if (string.IsNullOrEmpty(spec.TableType) || string.IsNullOrEmpty(spec.HelperType)
            || string.IsNullOrEmpty(spec.RegistryKey) || string.IsNullOrEmpty(spec.RegistryValue))
        {
            error = "FanCurve section is incomplete";
            return false;
        }

        TypeDefinition curveType = FindType(mod, spec.TableType);
        if (curveType == null) { error = "curve table type not found: " + spec.TableType; return false; }

        FieldDefinition performance = FindField(curveType, PerformanceField);
        FieldDefinition standard = FindField(curveType, StandardField);
        FieldDefinition quiet = FindField(curveType, QuietField);
        if (performance == null || standard == null || quiet == null)
        {
            error = "performance/standard/quiet table fields not all present on " + spec.TableType;
            return false;
        }

        TypeDefinition tableType = performance.FieldType.Resolve();
        if (tableType == null) { error = "fan mode table type does not resolve"; return false; }

        FieldDefinition modeField = FindField(tableType, "Mode");
        FieldDefinition cpuFan = FindField(tableType, "CPU_Fan");
        FieldDefinition cpuTup = FindField(tableType, "CPU_Tup");
        FieldDefinition cpuTdown = FindField(tableType, "CPU_Tdown");
        FieldDefinition gpuFan = FindField(tableType, "GPU_Fan");
        FieldDefinition gpuTup = FindField(tableType, "GPU_Tup");
        FieldDefinition gpuTdown = FindField(tableType, "GPU_Tdown");
        if (modeField == null || cpuFan == null || cpuTup == null || cpuTdown == null
            || gpuFan == null || gpuTup == null || gpuTdown == null)
        {
            error = "fan mode table fields differ from the supported shape";
            return false;
        }
        if (!IsByteArrayField(cpuFan) || !IsByteArrayField(cpuTup) || !IsByteArrayField(cpuTdown)
            || !IsByteArrayField(gpuFan) || !IsByteArrayField(gpuTup) || !IsByteArrayField(gpuTdown))
        {
            error = "fan mode table row fields are not byte arrays";
            return false;
        }

        TypeDefinition helperType = FindType(mod, spec.HelperType);
        bool helperExisted = helperType != null;
        MethodDefinition resolve;
        MethodDefinition build;
        if (helperExisted)
        {
            resolve = FindMethod(helperType, "Resolve");
            build = FindMethod(helperType, "Build");
            if (resolve == null || build == null)
            {
                error = "helper type exists but is missing Resolve/Build: " + spec.HelperType;
                return false;
            }
        }
        else
        {
            helperType = CreateHelperType(mod, spec.HelperType);
            build = EmitBuild(mod, helperType);
            resolve = EmitResolve(mod, helperType, spec, tableType, modeField,
                cpuFan, cpuTup, cpuTdown, gpuFan, gpuTup, gpuTdown, build);
            if (resolve == null)
            {
                error = "fan mode table has no parameterless constructor";
                return false;
            }
        }

        int already = 0;
        foreach (TypeDefinition type in AllTypes(mod))
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody) continue;
                if (method.DeclaringType == helperType) continue;

                if (CallsResolve(method, spec.HelperType))
                {
                    already += CountResolveCalls(method, spec.HelperType);
                    continue;
                }

                List<Instruction> found = FindSites(method, curveType.FullName);
                if (found.Count == 0) continue;

                int applied = 0;
                ILProcessor il = method.Body.GetILProcessor();
                foreach (Instruction site in found)
                {
                    il.InsertAfter(site, Instruction.Create(OpCodes.Call, resolve));
                    applied++;
                }

                if (applied > 0)
                {
                    // The call is stack-neutral, but keep one spare slot for safety.
                    method.Body.MaxStackSize += 1;
                    sites += applied;
                    Console.WriteLine("fanCurve  : " + Describe(type, method) + " (" + applied + " site"
                        + (applied == 1 ? "" : "s") + ")");
                }
            }
        }

        if (helperExisted)
        {
            sites += already;
            Console.WriteLine("fanCurve  : helper already present, " + already + " site(s) already overridden");
        }

        if (sites == 0)
        {
            error = "no fan curve apply sites found";
            return false;
        }
        return true;
    }

    private static List<Instruction> FindSites(MethodDefinition method, string curveTypeName)
    {
        List<Instruction> sites = new List<Instruction>();
        foreach (Instruction ins in method.Body.Instructions)
        {
            if (ins.OpCode != OpCodes.Ldfld) continue;
            FieldReference fr = ins.Operand as FieldReference;
            if (fr == null) continue;
            if (!string.Equals(fr.DeclaringType.FullName, curveTypeName, StringComparison.Ordinal)) continue;
            if (fr.Name != PerformanceField && fr.Name != StandardField && fr.Name != QuietField) continue;

            Instruction next = ins.Next;
            if (next == null) continue;
            if (next.OpCode != OpCodes.Callvirt && next.OpCode != OpCodes.Call) continue;
            MethodReference mr = next.Operand as MethodReference;
            if (mr == null || mr.Name != ApplyMethod) continue;
            sites.Add(ins);
        }
        return sites;
    }

    private static bool CallsResolve(MethodDefinition method, string helperTypeName)
    {
        foreach (Instruction ins in method.Body.Instructions)
        {
            if (ins.OpCode != OpCodes.Call && ins.OpCode != OpCodes.Callvirt) continue;
            MethodReference mr = ins.Operand as MethodReference;
            if (mr == null || mr.Name != "Resolve") continue;
            if (string.Equals(mr.DeclaringType.FullName, helperTypeName, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static int CountResolveCalls(MethodDefinition method, string helperTypeName)
    {
        int count = 0;
        foreach (Instruction ins in method.Body.Instructions)
        {
            if (ins.OpCode != OpCodes.Call && ins.OpCode != OpCodes.Callvirt) continue;
            MethodReference mr = ins.Operand as MethodReference;
            if (mr == null || mr.Name != "Resolve") continue;
            if (string.Equals(mr.DeclaringType.FullName, helperTypeName, StringComparison.Ordinal)) count++;
        }
        return count;
    }

    private static bool IsByteArrayField(FieldDefinition field)
    {
        return field.FieldType.MetadataType == MetadataType.Array
            && field.FieldType is ArrayType
            && ((ArrayType)field.FieldType).ElementType.MetadataType == MetadataType.Byte;
    }

    private static TypeDefinition CreateHelperType(ModuleDefinition mod, string fullName)
    {
        int dot = fullName.LastIndexOf('.');
        string ns = dot < 0 ? "" : fullName.Substring(0, dot);
        string name = dot < 0 ? fullName : fullName.Substring(dot + 1);
        TypeDefinition type = new TypeDefinition(ns, name,
            TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.Abstract | TypeAttributes.BeforeFieldInit,
            mod.ImportReference(typeof(object)));
        mod.Types.Add(type);
        return type;
    }

    // static byte[] Build(byte[] blob, int baseOffset, int component)
    private static MethodDefinition EmitBuild(ModuleDefinition mod, TypeDefinition type)
    {
        TypeReference byteArray = mod.ImportReference(typeof(byte[]));
        MethodDefinition build = new MethodDefinition("Build",
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, byteArray);
        build.Parameters.Add(new ParameterDefinition("blob", Mono.Cecil.ParameterAttributes.None, byteArray));
        build.Parameters.Add(new ParameterDefinition("baseOffset", Mono.Cecil.ParameterAttributes.None, mod.ImportReference(typeof(int))));
        build.Parameters.Add(new ParameterDefinition("component", Mono.Cecil.ParameterAttributes.None, mod.ImportReference(typeof(int))));
        type.Methods.Add(build);

        MethodBody body = new MethodBody(build);
        build.Body = body;
        body.InitLocals = true;
        VariableDefinition arr = new VariableDefinition(byteArray);
        VariableDefinition i = new VariableDefinition(mod.ImportReference(typeof(int)));
        body.Variables.Add(arr);
        body.Variables.Add(i);

        ILProcessor il = body.GetILProcessor();
        Instruction loop = Instruction.Create(OpCodes.Ldloc, i);
        Instruction end = Instruction.Create(OpCodes.Ldloc, arr);

        il.Append(Instruction.Create(OpCodes.Ldc_I4_S, (sbyte)16));
        il.Append(Instruction.Create(OpCodes.Newarr, mod.ImportReference(typeof(byte))));
        il.Append(Instruction.Create(OpCodes.Stloc, arr));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_0));
        il.Append(Instruction.Create(OpCodes.Stloc, i));
        il.Append(loop);
        il.Append(Instruction.Create(OpCodes.Ldc_I4_S, (sbyte)16));
        il.Append(Instruction.Create(OpCodes.Bge_S, end));
        il.Append(Instruction.Create(OpCodes.Ldloc, arr));
        il.Append(Instruction.Create(OpCodes.Ldloc, i));
        il.Append(Instruction.Create(OpCodes.Ldarg_0));
        il.Append(Instruction.Create(OpCodes.Ldarg_1));
        il.Append(Instruction.Create(OpCodes.Ldloc, i));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_3));
        il.Append(Instruction.Create(OpCodes.Mul));
        il.Append(Instruction.Create(OpCodes.Add));
        il.Append(Instruction.Create(OpCodes.Ldarg_2));
        il.Append(Instruction.Create(OpCodes.Add));
        il.Append(Instruction.Create(OpCodes.Ldelem_U1));
        il.Append(Instruction.Create(OpCodes.Stelem_I1));
        il.Append(Instruction.Create(OpCodes.Ldloc, i));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.Add));
        il.Append(Instruction.Create(OpCodes.Stloc, i));
        il.Append(Instruction.Create(OpCodes.Br_S, loop));
        il.Append(end);
        il.Append(Instruction.Create(OpCodes.Ret));

        body.MaxStackSize = 8;
        return build;
    }

    private static MethodDefinition EmitResolve(ModuleDefinition mod, TypeDefinition helperType,
        FanCurveSpec spec, TypeDefinition tableType, FieldDefinition modeField,
        FieldDefinition cpuFan, FieldDefinition cpuTup, FieldDefinition cpuTdown,
        FieldDefinition gpuFan, FieldDefinition gpuTup, FieldDefinition gpuTdown,
        MethodDefinition build)
    {
        MethodDefinition ctor = FindCtor(tableType);
        if (ctor == null) return null;

        TypeReference tableRef = mod.ImportReference(tableType);
        MethodDefinition resolve = new MethodDefinition("Resolve",
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, tableRef);
        resolve.Parameters.Add(new ParameterDefinition("table", Mono.Cecil.ParameterAttributes.None, tableRef));
        helperType.Methods.Add(resolve);

        MethodBody body = new MethodBody(resolve);
        resolve.Body = body;
        body.InitLocals = true;
        TypeReference byteArray = mod.ImportReference(typeof(byte[]));
        VariableDefinition blob = new VariableDefinition(byteArray);
        VariableDefinition mode = new VariableDefinition(mod.ImportReference(typeof(int)));
        VariableDefinition mask = new VariableDefinition(mod.ImportReference(typeof(int)));
        VariableDefinition bit = new VariableDefinition(mod.ImportReference(typeof(int)));
        VariableDefinition clone = new VariableDefinition(tableRef);
        VariableDefinition result = new VariableDefinition(tableRef);
        body.Variables.Add(blob);
        body.Variables.Add(mode);
        body.Variables.Add(mask);
        body.Variables.Add(bit);
        body.Variables.Add(clone);
        body.Variables.Add(result);

        System.Reflection.MethodInfo getValue = typeof(Microsoft.Win32.Registry).GetMethod("GetValue",
            new Type[] { typeof(string), typeof(string), typeof(object) });
        MethodReference getValueRef = mod.ImportReference(getValue);

        ILProcessor il = body.GetILProcessor();
        Instruction fallback = Instruction.Create(OpCodes.Ldarg_0);
        Instruction storeResult = Instruction.Create(OpCodes.Stloc, result);
        Instruction loadResult = Instruction.Create(OpCodes.Ldloc, result);
        Instruction ret = Instruction.Create(OpCodes.Ret);
        Instruction catchPop = Instruction.Create(OpCodes.Pop);
        Instruction haveCustom = Instruction.Create(OpCodes.Nop);

        Instruction first = Instruction.Create(OpCodes.Ldarg_0);
        il.Append(first);
        il.Append(Instruction.Create(OpCodes.Brfalse, fallback));

        // mode = table.Mode; refuse anything outside 1..3 (whisper is mode 4)
        il.Append(Instruction.Create(OpCodes.Ldarg_0));
        il.Append(Instruction.Create(OpCodes.Ldfld, modeField));
        il.Append(Instruction.Create(OpCodes.Stloc, mode));
        il.Append(Instruction.Create(OpCodes.Ldloc, mode));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.Sub));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_2));
        il.Append(Instruction.Create(OpCodes.Bgt_Un, fallback));

        // blob = Registry.GetValue(key, value, null) as byte[]
        il.Append(Instruction.Create(OpCodes.Ldstr, spec.RegistryKey));
        il.Append(Instruction.Create(OpCodes.Ldstr, spec.RegistryValue));
        il.Append(Instruction.Create(OpCodes.Ldnull));
        il.Append(Instruction.Create(OpCodes.Call, getValueRef));
        il.Append(Instruction.Create(OpCodes.Isinst, byteArray));
        il.Append(Instruction.Create(OpCodes.Stloc, blob));
        il.Append(Instruction.Create(OpCodes.Ldloc, blob));
        il.Append(Instruction.Create(OpCodes.Brfalse, fallback));
        il.Append(Instruction.Create(OpCodes.Ldloc, blob));
        il.Append(Instruction.Create(OpCodes.Ldlen));
        il.Append(Instruction.Create(OpCodes.Conv_I4));
        il.Append(Instruction.Create(OpCodes.Ldc_I4, BlobLength));
        il.Append(Instruction.Create(OpCodes.Bne_Un, fallback));
        il.Append(Instruction.Create(OpCodes.Ldloc, blob));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_0));
        il.Append(Instruction.Create(OpCodes.Ldelem_U1));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.Bne_Un, fallback));

        // mask = blob[1]; bit = (mode - 1) * 2
        il.Append(Instruction.Create(OpCodes.Ldloc, blob));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.Ldelem_U1));
        il.Append(Instruction.Create(OpCodes.Stloc, mask));
        il.Append(Instruction.Create(OpCodes.Ldloc, mode));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.Sub));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_2));
        il.Append(Instruction.Create(OpCodes.Mul));
        il.Append(Instruction.Create(OpCodes.Stloc, bit));

        // No custom bit for this mode's CPU and GPU tables: keep the vendor's table object.
        il.Append(Instruction.Create(OpCodes.Ldloc, mask));
        il.Append(Instruction.Create(OpCodes.Ldloc, bit));
        il.Append(Instruction.Create(OpCodes.Shr));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.And));
        il.Append(Instruction.Create(OpCodes.Brtrue, haveCustom));
        il.Append(Instruction.Create(OpCodes.Ldloc, mask));
        il.Append(Instruction.Create(OpCodes.Ldloc, bit));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.Add));
        il.Append(Instruction.Create(OpCodes.Shr));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.And));
        il.Append(Instruction.Create(OpCodes.Brfalse, fallback));

        il.Append(haveCustom);
        il.Append(Instruction.Create(OpCodes.Newobj, ctor));
        il.Append(Instruction.Create(OpCodes.Stloc, clone));
        il.Append(Instruction.Create(OpCodes.Ldloc, clone));
        il.Append(Instruction.Create(OpCodes.Ldarg_0));
        il.Append(Instruction.Create(OpCodes.Ldfld, modeField));
        il.Append(Instruction.Create(OpCodes.Stfld, modeField));

        EmitAssign(il, clone, mask, bit, blob, cpuFan, 2, false, build);
        EmitAssign(il, clone, mask, bit, blob, cpuTup, 0, false, build);
        EmitAssign(il, clone, mask, bit, blob, cpuTdown, 1, false, build);
        EmitAssign(il, clone, mask, bit, blob, gpuFan, 2, true, build);
        EmitAssign(il, clone, mask, bit, blob, gpuTup, 0, true, build);
        EmitAssign(il, clone, mask, bit, blob, gpuTdown, 1, true, build);

        il.Append(Instruction.Create(OpCodes.Ldloc, clone));
        il.Append(Instruction.Create(OpCodes.Stloc, result));
        il.Append(Instruction.Create(OpCodes.Leave, loadResult));

        il.Append(fallback);
        il.Append(storeResult);
        il.Append(Instruction.Create(OpCodes.Leave, loadResult));

        il.Append(catchPop);
        il.Append(Instruction.Create(OpCodes.Ldarg_0));
        il.Append(Instruction.Create(OpCodes.Stloc, result));
        il.Append(Instruction.Create(OpCodes.Leave, loadResult));

        il.Append(loadResult);
        il.Append(ret);

        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
        {
            CatchType = mod.ImportReference(typeof(object)),
            TryStart = first,
            TryEnd = catchPop,
            HandlerStart = catchPop,
            HandlerEnd = loadResult
        });

        body.MaxStackSize = 8;
        return resolve;
    }

    // clone.<field> = mask bit set ? Build(blob, 2 + bitIndex * 48, component) : table.<field>
    private static void EmitAssign(ILProcessor il, VariableDefinition clone, VariableDefinition mask,
        VariableDefinition bit, VariableDefinition blob, FieldDefinition field, int component,
        bool gpu, MethodReference build)
    {
        Instruction useOriginal = Instruction.Create(OpCodes.Ldarg_0);
        Instruction done = Instruction.Create(OpCodes.Nop);

        il.Append(Instruction.Create(OpCodes.Ldloc, clone));
        il.Append(Instruction.Create(OpCodes.Ldloc, mask));
        il.Append(Instruction.Create(OpCodes.Ldloc, bit));
        if (gpu)
        {
            il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
            il.Append(Instruction.Create(OpCodes.Add));
        }
        il.Append(Instruction.Create(OpCodes.Shr));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.And));
        il.Append(Instruction.Create(OpCodes.Brfalse, useOriginal));

        il.Append(Instruction.Create(OpCodes.Ldloc, blob));
        il.Append(Instruction.Create(OpCodes.Ldloc, bit));
        if (gpu)
        {
            il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
            il.Append(Instruction.Create(OpCodes.Add));
        }
        il.Append(Instruction.Create(OpCodes.Ldc_I4_S, (sbyte)48));
        il.Append(Instruction.Create(OpCodes.Mul));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_2));
        il.Append(Instruction.Create(OpCodes.Add));
        il.Append(Instruction.Create(OpCodes.Ldc_I4, component));
        il.Append(Instruction.Create(OpCodes.Call, build));
        il.Append(Instruction.Create(OpCodes.Br, done));

        il.Append(useOriginal);
        il.Append(Instruction.Create(OpCodes.Ldfld, field));
        il.Append(done);
        il.Append(Instruction.Create(OpCodes.Stfld, field));
    }

    private static MethodDefinition FindCtor(TypeDefinition type)
    {
        foreach (MethodDefinition m in type.Methods)
        {
            if (m.Name == ".ctor" && m.Parameters.Count == 0) return m;
        }
        return null;
    }

    private static TypeDefinition FindType(ModuleDefinition mod, string fullName)
    {
        foreach (TypeDefinition t in AllTypes(mod))
            if (string.Equals(t.FullName, fullName, StringComparison.Ordinal)) return t;
        return null;
    }

    private static FieldDefinition FindField(TypeDefinition type, string name)
    {
        foreach (FieldDefinition f in type.Fields)
            if (string.Equals(f.Name, name, StringComparison.Ordinal)) return f;
        return null;
    }

    private static MethodDefinition FindMethod(TypeDefinition type, string name)
    {
        foreach (MethodDefinition m in type.Methods)
            if (string.Equals(m.Name, name, StringComparison.Ordinal)) return m;
        return null;
    }

    private static IEnumerable<TypeDefinition> AllTypes(ModuleDefinition mod)
    {
        foreach (TypeDefinition t in mod.Types)
        {
            yield return t;
            foreach (TypeDefinition n in Nested(t)) yield return n;
        }
    }

    private static IEnumerable<TypeDefinition> Nested(TypeDefinition t)
    {
        foreach (TypeDefinition n in t.NestedTypes)
        {
            yield return n;
            foreach (TypeDefinition nn in Nested(n)) yield return nn;
        }
    }

    private static string Describe(TypeDefinition type, MethodDefinition method)
    {
        return type.FullName + "::" + method.Name;
    }
}
