using System;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal sealed class PowerWallSpec
{
    public string Field { get; set; }
    public int ExpectedSites { get; set; }
    public string HelperType { get; set; }
    public string RegistryKey { get; set; }
    public string RegistryValue { get; set; }
}

// Second patch kind: the vendor has no WCF parameter surface for PL1/PL2, so the per-mode wall
// is overridden where the cached value is handed to PerfMode::SetEcPowerMode. The original
// ldfld stays in place and the override is inserted after it, which keeps the null-dereference
// semantics of the unpatched code: if List.Find returned null the original ldfld still throws
// here, instead of a helper fallback silently writing 0 into EC 1923.
internal static class PowerWallPatch
{
    public static bool Apply(ModuleDefinition mod, PowerWallSpec spec, out int sites, out string error)
    {
        sites = 0;
        error = null;

        if (spec == null)
        {
            error = "spec has no PowerWall section";
            return false;
        }
        if (string.IsNullOrEmpty(spec.Field) || string.IsNullOrEmpty(spec.HelperType)
            || string.IsNullOrEmpty(spec.RegistryKey) || string.IsNullOrEmpty(spec.RegistryValue))
        {
            error = "PowerWall section is incomplete";
            return false;
        }

        TypeDefinition dataType = FindType(mod, spec.Field);
        if (dataType == null) { error = "data type not found: " + spec.Field; return false; }
        FieldDefinition modeField = FindField(dataType, "Mode");
        FieldDefinition pl1Field = FindField(dataType, "PL1");
        FieldDefinition pl2Field = FindField(dataType, "PL2");
        if (modeField == null || pl1Field == null || pl2Field == null)
        {
            error = "Mode/PL1/PL2 fields not all present on " + spec.Field;
            return false;
        }

        MethodDefinition resolve = FindHelper(mod, spec.HelperType);
        bool helperExisted = resolve != null;
        if (resolve == null)
        {
            resolve = EmitHelper(mod, spec);
        }

        int already = 0;
        foreach (TypeDefinition type in AllTypes(mod))
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody) continue;
                if (method == resolve) continue;

                if (CallsResolve(method, resolve))
                {
                    already += CountSites(method, pl1Field, pl2Field);
                    continue;
                }

                List<Instruction> found = FindSites(method, pl1Field, pl2Field);
                if (found.Count == 0) continue;

                int applied = 0;
                foreach (Instruction site in found)
                {
                    FieldReference field = (FieldReference)site.Operand;
                    bool isPl2 = field.Name == "PL2";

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
                    Instruction flag = Instruction.Create(isPl2 ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                    Instruction call = Instruction.Create(OpCodes.Call, resolve);

                    il.InsertAfter(site, load);
                    il.InsertAfter(load, mode);
                    il.InsertAfter(mode, flag);
                    il.InsertAfter(flag, call);
                    applied++;
                }

                if (applied > 0)
                {
                    // the inserted sequence peaks two slots above the original ldfld: the object
                    // reload plus the mode/flag pair that the call consumes
                    method.Body.MaxStackSize += 2;
                    sites += applied;
                    Console.WriteLine("wall      : " + Describe(type, method) + " (" + applied + " site"
                        + (applied == 1 ? "" : "s") + ")");
                }
            }
        }

        if (helperExisted)
        {
            sites += already;
            Console.WriteLine("wall      : helper already present, " + already + " site(s) already overridden");
        }

        if (sites == 0)
        {
            error = "no power wall write-back sites found";
            return false;
        }
        return true;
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

    private static MethodDefinition FindHelper(ModuleDefinition mod, string helperTypeName)
    {
        TypeDefinition t = FindType(mod, helperTypeName);
        if (t == null) return null;
        foreach (MethodDefinition m in t.Methods)
            if (m.Name == "Resolve") return m;
        return null;
    }

    private static bool CallsResolve(MethodDefinition method, MethodDefinition resolve)
    {
        foreach (Instruction ins in method.Body.Instructions)
        {
            if (ins.OpCode != OpCodes.Call && ins.OpCode != OpCodes.Callvirt) continue;
            MethodReference mr = ins.Operand as MethodReference;
            if (mr != null && mr.Name == "Resolve"
                && string.Equals(mr.DeclaringType.FullName, resolve.DeclaringType.FullName, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static int CountSites(MethodDefinition method, FieldDefinition pl1, FieldDefinition pl2)
    {
        return FindSites(method, pl1, pl2).Count;
    }

    private static List<Instruction> FindSites(MethodDefinition method, FieldDefinition pl1, FieldDefinition pl2)
    {
        List<Instruction> sites = new List<Instruction>();
        foreach (Instruction ins in method.Body.Instructions)
        {
            if (ins.OpCode != OpCodes.Ldfld) continue;
            FieldReference fr = ins.Operand as FieldReference;
            if (fr == null) continue;
            if (!string.Equals(fr.DeclaringType.FullName, pl1.DeclaringType.FullName, StringComparison.Ordinal)) continue;
            if (fr.Name != pl1.Name && fr.Name != pl2.Name) continue;
            sites.Add(ins);
        }
        return sites;
    }

    // The object reference must be reloaded for the Mode read. Only the shapes the vendor
    // actually uses are accepted; anything else refuses the whole patch rather than guessing.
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

    private static MethodDefinition EmitHelper(ModuleDefinition mod, PowerWallSpec spec)
    {
        int dot = spec.HelperType.LastIndexOf('.');
        string ns = dot < 0 ? "" : spec.HelperType.Substring(0, dot);
        string name = dot < 0 ? spec.HelperType : spec.HelperType.Substring(dot + 1);

        TypeDefinition type = new TypeDefinition(ns, name,
            TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.Abstract | TypeAttributes.BeforeFieldInit,
            mod.ImportReference(typeof(object)));
        mod.Types.Add(type);

        MethodDefinition resolve = new MethodDefinition("Resolve",
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            mod.ImportReference(typeof(byte)));
        resolve.Parameters.Add(new ParameterDefinition("original", Mono.Cecil.ParameterAttributes.None, mod.ImportReference(typeof(byte))));
        resolve.Parameters.Add(new ParameterDefinition("mode", Mono.Cecil.ParameterAttributes.None, mod.ImportReference(typeof(int))));
        resolve.Parameters.Add(new ParameterDefinition("pl2", Mono.Cecil.ParameterAttributes.None, mod.ImportReference(typeof(bool))));
        type.Methods.Add(resolve);

        Mono.Cecil.Cil.MethodBody body = new Mono.Cecil.Cil.MethodBody(resolve);
        resolve.Body = body;
        body.InitLocals = true;
        VariableDefinition blob = new VariableDefinition(mod.ImportReference(typeof(byte[])));
        VariableDefinition index = new VariableDefinition(mod.ImportReference(typeof(int)));
        VariableDefinition result = new VariableDefinition(mod.ImportReference(typeof(byte)));
        body.Variables.Add(blob);
        body.Variables.Add(index);
        body.Variables.Add(result);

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

        // try: validate mode, read the blob, index it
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
        il.Append(Instruction.Create(OpCodes.Stloc, result));
        Instruction leaveOk = Instruction.Create(OpCodes.Leave_S, loadResult);
        il.Append(leaveOk);

        // fallback inside the try: keep the vendor's cached value
        il.Append(fallback);
        il.Append(storeResult);
        Instruction leaveFallback = Instruction.Create(OpCodes.Leave_S, loadResult);
        il.Append(leaveFallback);

        // catch-all: a missing/corrupt registry must never change what the vendor writes
        il.Append(catchPop);
        il.Append(Instruction.Create(OpCodes.Ldarg_0));
        il.Append(Instruction.Create(OpCodes.Stloc, result));
        Instruction leaveCatch = Instruction.Create(OpCodes.Leave_S, loadResult);
        il.Append(leaveCatch);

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
}