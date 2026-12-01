using System;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal sealed class GpuPowerWallSpec
{
    public string Field { get; set; }
    public int ExpectedSites { get; set; }
    public string HelperType { get; set; }
    public string RegistryKey { get; set; }
    public string RegistryValue { get; set; }
}

// Third patch kind: dGPU TGP and Dynamic Boost. Structurally parallel to the CPU wall pass, with
// two differences that matter. The enable flags are patched too, because the vendor ships Balanced
// and BatterySaver with cTGP disabled and a value alone would never reach EC. And two of the CTGP
// reads feed a "CTGP > 10 ? CTGP - 10" branch instead of a setter call, so selecting only the reads
// that sit next to a setter would leave that third write-back path on factory values.
//
// The helper lives on its own type: both passes edit the same two apply methods, and the CPU pass
// decides "already patched" by method name plus declaring type, so sharing a type would make the
// two passes' idempotency checks see each other's work.
internal static class GpuPowerWallPatch
{
    private const string TgpValue = "CTGP";
    private const string TgpEnable = "bEnalbeCTGP";
    private const string DbValue = "DB";
    private const string DbEnable = "bEnableDB";

    public static bool Apply(ModuleDefinition mod, GpuPowerWallSpec spec, out int sites, out string error)
    {
        sites = 0;
        error = null;

        if (spec == null)
        {
            error = "spec has no GpuPowerWall section";
            return false;
        }
        if (string.IsNullOrEmpty(spec.Field) || string.IsNullOrEmpty(spec.HelperType)
            || string.IsNullOrEmpty(spec.RegistryKey) || string.IsNullOrEmpty(spec.RegistryValue))
        {
            error = "GpuPowerWall section is incomplete";
            return false;
        }

        TypeDefinition dataType = FindType(mod, spec.Field);
        if (dataType == null) { error = "data type not found: " + spec.Field; return false; }

        FieldDefinition modeField = FindField(dataType, "Mode");
        FieldDefinition tgpValue = FindField(dataType, TgpValue);
        FieldDefinition tgpEnable = FindField(dataType, TgpEnable);
        FieldDefinition dbValue = FindField(dataType, DbValue);
        FieldDefinition dbEnable = FindField(dataType, DbEnable);
        if (modeField == null || tgpValue == null || tgpEnable == null || dbValue == null || dbEnable == null)
        {
            error = "Mode/CTGP/bEnalbeCTGP/DB/bEnableDB fields not all present on " + spec.Field;
            return false;
        }
        if (tgpValue.FieldType.MetadataType != MetadataType.Byte || dbValue.FieldType.MetadataType != MetadataType.Byte
            || tgpEnable.FieldType.MetadataType != MetadataType.Boolean
            || dbEnable.FieldType.MetadataType != MetadataType.Boolean)
        {
            error = "GPU wall field types differ from the supported shape";
            return false;
        }

        TypeDefinition helperType = FindType(mod, spec.HelperType);
        bool helperExisted = helperType != null;
        MethodDefinition resolve;
        MethodDefinition resolveEnable;
        if (helperExisted)
        {
            resolve = FindMethod(helperType, "Resolve");
            resolveEnable = FindMethod(helperType, "ResolveEnable");
            if (resolve == null || resolveEnable == null)
            {
                error = "helper type exists but is missing Resolve/ResolveEnable: " + spec.HelperType;
                return false;
            }
        }
        else
        {
            helperType = CreateHelperType(mod, spec.HelperType);
            resolve = EmitResolve(mod, helperType, spec, false);
            resolveEnable = EmitResolve(mod, helperType, spec, true);
        }

        int already = 0;
        foreach (TypeDefinition type in AllTypes(mod))
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody) continue;
                if (method.DeclaringType == helperType) continue;

                if (CallsHelper(method, spec.HelperType))
                {
                    already += FindSites(method, spec.Field).Count;
                    continue;
                }

                List<Instruction> found = FindSites(method, spec.Field);
                if (found.Count == 0) continue;

                int applied = 0;
                foreach (Instruction site in found)
                {
                    FieldReference field = (FieldReference)site.Operand;
                    bool isDb = field.Name == DbValue || field.Name == DbEnable;
                    bool isEnable = field.Name == TgpEnable || field.Name == DbEnable;

                    Instruction load = CloneObjectLoad(site.Previous);
                    if (load == null)
                    {
                        error = "unexpected shape before " + Describe(type, method) + " " + site.Offset.ToString("X4")
                            + ": expected a local/argument load, got "
                            + (site.Previous == null ? "<none>" : site.Previous.OpCode.Name);
                        return false;
                    }

                    ILProcessor il = method.Body.GetILProcessor();
                    Instruction mode = Instruction.Create(OpCodes.Ldfld, modeField);
                    Instruction flag = Instruction.Create(isDb ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                    Instruction call = Instruction.Create(OpCodes.Call, isEnable ? resolveEnable : resolve);

                    il.InsertAfter(site, load);
                    il.InsertAfter(load, mode);
                    il.InsertAfter(mode, flag);
                    il.InsertAfter(flag, call);
                    applied++;
                }

                if (applied > 0)
                {
                    method.Body.MaxStackSize += 2;
                    sites += applied;
                    Console.WriteLine("gpuWall   : " + Describe(type, method) + " (" + applied + " site"
                        + (applied == 1 ? "" : "s") + ")");
                }
            }
        }

        if (helperExisted)
        {
            sites += already;
            Console.WriteLine("gpuWall   : helper already present, " + already + " site(s) already overridden");
        }

        if (sites == 0)
        {
            error = "no GPU power wall write-back sites found";
            return false;
        }
        return true;
    }

    private static List<Instruction> FindSites(MethodDefinition method, string dataTypeName)
    {
        List<Instruction> sites = new List<Instruction>();
        foreach (Instruction ins in method.Body.Instructions)
        {
            if (ins.OpCode != OpCodes.Ldfld) continue;
            FieldReference fr = ins.Operand as FieldReference;
            if (fr == null) continue;
            if (!string.Equals(fr.DeclaringType.FullName, dataTypeName, StringComparison.Ordinal)) continue;
            if (fr.Name != TgpValue && fr.Name != TgpEnable && fr.Name != DbValue && fr.Name != DbEnable) continue;
            sites.Add(ins);
        }
        return sites;
    }

    private static bool CallsHelper(MethodDefinition method, string helperTypeName)
    {
        foreach (Instruction ins in method.Body.Instructions)
        {
            if (ins.OpCode != OpCodes.Call && ins.OpCode != OpCodes.Callvirt) continue;
            MethodReference mr = ins.Operand as MethodReference;
            if (mr == null) continue;
            if (mr.Name != "Resolve" && mr.Name != "ResolveEnable") continue;
            if (string.Equals(mr.DeclaringType.FullName, helperTypeName, StringComparison.Ordinal)) return true;
        }
        return false;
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

    // One emitter for both shapes. The value variant returns the blob byte; the enable variant
    // returns (byte != 0), which is exactly how the vendor's own factory table encodes "off".
    private static MethodDefinition EmitResolve(ModuleDefinition mod, TypeDefinition type,
        GpuPowerWallSpec spec, bool enable)
    {
        TypeReference resultType = mod.ImportReference(enable ? typeof(bool) : typeof(byte));
        MethodDefinition resolve = new MethodDefinition(enable ? "ResolveEnable" : "Resolve",
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, resultType);
        resolve.Parameters.Add(new ParameterDefinition("original", Mono.Cecil.ParameterAttributes.None, resultType));
        resolve.Parameters.Add(new ParameterDefinition("mode", Mono.Cecil.ParameterAttributes.None, mod.ImportReference(typeof(int))));
        resolve.Parameters.Add(new ParameterDefinition("db", Mono.Cecil.ParameterAttributes.None, mod.ImportReference(typeof(bool))));
        type.Methods.Add(resolve);

        MethodBody body = new MethodBody(resolve);
        resolve.Body = body;
        body.InitLocals = true;
        VariableDefinition blob = new VariableDefinition(mod.ImportReference(typeof(byte[])));
        VariableDefinition index = new VariableDefinition(mod.ImportReference(typeof(int)));
        VariableDefinition result = new VariableDefinition(resultType);
        VariableDefinition raw = new VariableDefinition(mod.ImportReference(typeof(byte)));
        body.Variables.Add(blob);
        body.Variables.Add(index);
        body.Variables.Add(result);
        body.Variables.Add(raw);

        System.Reflection.MethodInfo getValue = typeof(Microsoft.Win32.Registry).GetMethod("GetValue",
            new Type[] { typeof(string), typeof(string), typeof(object) });
        MethodReference getValueRef = mod.ImportReference(getValue);
        TypeReference byteArray = mod.ImportReference(typeof(byte[]));

        ILProcessor il = body.GetILProcessor();
        Instruction fallback = Instruction.Create(OpCodes.Ldarg_0);
        Instruction storeResult = Instruction.Create(OpCodes.Stloc, result);
        Instruction loadResult = Instruction.Create(OpCodes.Ldloc, result);
        Instruction ret = Instruction.Create(OpCodes.Ret);
        Instruction catchPop = Instruction.Create(OpCodes.Pop);

        Instruction first = Instruction.Create(OpCodes.Ldarg_1);
        il.Append(first);
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.Blt_S, fallback));
        il.Append(Instruction.Create(OpCodes.Ldarg_1));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_4));
        il.Append(Instruction.Create(OpCodes.Bgt_S, fallback));
        il.Append(Instruction.Create(OpCodes.Ldstr, spec.RegistryKey));
        il.Append(Instruction.Create(OpCodes.Ldstr, spec.RegistryValue));
        il.Append(Instruction.Create(OpCodes.Ldnull));
        il.Append(Instruction.Create(OpCodes.Call, getValueRef));
        il.Append(Instruction.Create(OpCodes.Isinst, byteArray));
        il.Append(Instruction.Create(OpCodes.Stloc, blob));
        il.Append(Instruction.Create(OpCodes.Ldloc, blob));
        il.Append(Instruction.Create(OpCodes.Brfalse_S, fallback));
        il.Append(Instruction.Create(OpCodes.Ldloc, blob));
        il.Append(Instruction.Create(OpCodes.Ldlen));
        il.Append(Instruction.Create(OpCodes.Conv_I4));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_8));
        il.Append(Instruction.Create(OpCodes.Bne_Un_S, fallback));
        il.Append(Instruction.Create(OpCodes.Ldarg_1));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.Sub));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_2));
        il.Append(Instruction.Create(OpCodes.Mul));
        il.Append(Instruction.Create(OpCodes.Ldarg_2));
        il.Append(Instruction.Create(OpCodes.Add));
        il.Append(Instruction.Create(OpCodes.Stloc, index));
        il.Append(Instruction.Create(OpCodes.Ldloc, blob));
        il.Append(Instruction.Create(OpCodes.Ldloc, index));
        il.Append(Instruction.Create(OpCodes.Ldelem_U1));
        if (enable)
        {
            il.Append(Instruction.Create(OpCodes.Stloc, raw));
            il.Append(Instruction.Create(OpCodes.Ldloc, raw));
            il.Append(Instruction.Create(OpCodes.Ldc_I4_0));
            il.Append(Instruction.Create(OpCodes.Cgt_Un));
        }
        il.Append(Instruction.Create(OpCodes.Stloc, result));
        il.Append(Instruction.Create(OpCodes.Leave_S, loadResult));

        il.Append(fallback);
        il.Append(storeResult);
        il.Append(Instruction.Create(OpCodes.Leave_S, loadResult));

        il.Append(catchPop);
        il.Append(Instruction.Create(OpCodes.Ldarg_0));
        il.Append(Instruction.Create(OpCodes.Stloc, result));
        il.Append(Instruction.Create(OpCodes.Leave_S, loadResult));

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

        body.MaxStackSize = 4;
        return resolve;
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

    // Same whitelist as the CPU pass: anything else refuses the whole patch rather than guessing.
    private static Instruction CloneObjectLoad(Instruction previous)
    {
        if (previous == null) return null;
        OpCode op = previous.OpCode;
        if (op == OpCodes.Ldloc_0 || op == OpCodes.Ldloc_1 || op == OpCodes.Ldloc_2 || op == OpCodes.Ldloc_3
            || op == OpCodes.Ldarg_0 || op == OpCodes.Ldarg_1 || op == OpCodes.Ldarg_2 || op == OpCodes.Ldarg_3)
            return Instruction.Create(op);
        if (op == OpCodes.Ldloc || op == OpCodes.Ldloc_S)
            return Instruction.Create(op, (VariableDefinition)previous.Operand);
        if (op == OpCodes.Ldarg || op == OpCodes.Ldarg_S)
            return Instruction.Create(op, (ParameterDefinition)previous.Operand);
        return null;
    }
}