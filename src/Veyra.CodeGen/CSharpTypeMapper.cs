using Veyra.Core.Types;
using Veyra.Semantics;

namespace Veyra.CodeGen;

/// <summary>Maps Veyra IR types to C# source type names.</summary>
public static class CSharpTypeMapper
{
    public static string Map(VeyraType type)
    {
        switch (type.Kind)
        {
            case TypeKind.Int: return "int";
            case TypeKind.UInt: return "uint";
            case TypeKind.Byte: return "byte";
            case TypeKind.SByte: return "sbyte";
            case TypeKind.Short: return "short";
            case TypeKind.UShort: return "ushort";
            case TypeKind.Long: return "long";
            case TypeKind.ULong: return "ulong";
            case TypeKind.Float: return "float";
            case TypeKind.Double: return "double";
            case TypeKind.Decimal: return "decimal";
            case TypeKind.Number: return "global::Veyra.Runtime.VeyraNumber";
            case TypeKind.Range: return "global::Veyra.Runtime.VeyraRange";
            case TypeKind.Bool: return "bool";
            case TypeKind.Char: return "char";
            case TypeKind.String: return "string";
            case TypeKind.Void: return "void";
            case TypeKind.Dynamic: return "object";
            case TypeKind.Null: return "object";
            case TypeKind.Error: return "object";
            case TypeKind.List:
            {
                var list = (ListType)type;
                if (list.ElementType.Kind == TypeKind.Dynamic) return "global::Veyra.Runtime.VeyraDynamicList";
                return "global::Veyra.Runtime.VeyraList<" + Map(list.ElementType) + ">";
            }
            case TypeKind.FixedArray:
                return Map(((FixedArrayType)type).ElementType) + "[]";
            case TypeKind.Set:
                return "global::Veyra.Runtime.VeyraSet<" + Map(((SetType)type).ElementType) + ">";
            case TypeKind.Dict:
                return "global::Veyra.Runtime.VeyraDict<" + Map(((DictType)type).ValueType) + ">";
            case TypeKind.Class:
                return CSharpNaming.Sanitize(((ClassType)type).Symbol.CSharpTypeName);
            case TypeKind.Struct:
                return CSharpNaming.Sanitize(((StructType)type).Symbol.CSharpTypeName);
            case TypeKind.Enum:
                return CSharpNaming.Sanitize(((EnumType)type).Symbol.CSharpTypeName);
            case TypeKind.Function:
            {
                var function = (FunctionType)type;
                if (function.ReturnType.Kind == TypeKind.Void)
                {
                    if (function.ParameterTypes.Count == 0) return "global::System.Action";
                    return "global::System.Action<" + string.Join(", ", function.ParameterTypes.Select(Map)) + ">";
                }
                var parts = function.ParameterTypes.Select(Map).Append(Map(function.ReturnType));
                return "global::System.Func<" + string.Join(", ", parts) + ">";
            }
            case TypeKind.External:
                return ((ExternalType)type).CSharpName;
            default:
                return "object";
        }
    }

    public static string MapDelegate(FunctionType type) => Map(type);
}
