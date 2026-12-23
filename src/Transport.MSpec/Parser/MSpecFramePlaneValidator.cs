using System;
using System.Collections.Generic;
using System.Linq;
using Transport.MSpec.Ast;

namespace Transport.MSpec.Parser
{
    internal static class MSpecFramePlaneValidator
    {
        /// <summary>校验一个（已合并的）MSpecFile；违规抛 <see cref="MSpecParseException"/>。</summary>
        public static void Validate(MSpecFile file)
        {
            List<string> errors = [];
            Dictionary<string, ComplexTypeDefinition> types = new(StringComparer.Ordinal);
            foreach (ComplexTypeDefinition type in file.Types)
            {
                types[type.Name] = type;
            }

            foreach (ComplexTypeDefinition type in file.Types)
            {
                CheckNearMissNames(type.Attributes, $"type '{type.Name}'");
                foreach (FieldDefinition field in FieldsOf(type))
                {
                    CheckField(field, type.Name);
                }
            }

            foreach (FieldDefinition field in file.Globals)
            {
                CheckField(field, "<globals>");
            }

            foreach (FieldDefinition field in file.Context)
            {
                CheckField(field, "<context>");
            }

            if (errors.Count > 0)
            {
                throw new MSpecParseException(
                    $"MSpec frame-plane primitive validation failed ({errors.Count} error(s)):{Environment.NewLine}" +
                    string.Join(Environment.NewLine, errors));
            }

            return;

            void CheckNearMissNames(List<Ast.Attribute> attributes, string where)
            {
                foreach (Ast.Attribute attribute in attributes)
                {
                    if (MSpecFramePlane.IsNearMissAttributeName(attribute.Name))
                    {
                        errors.Add($"{where}: attribute '{attribute.Name}' is not a known name and is one edit away from the "
                                   + $"frame-plane attribute '{ClosestFamilyName(attribute.Name)}' — it would be silently "
                                   + "ignored by the engine.");
                    }
                }
            }

            void CheckField(FieldDefinition field, string typeName)
            {
                string where = $"type '{typeName}' field '{FieldNameOf(field)}'";
                CheckNearMissNames(field.Attributes, where);

                Ast.Attribute? stuff = MSpecFramePlane.Find(field.Attributes, MSpecFramePlane.StuffAttributeName);
                Ast.Attribute? stuffEnd = MSpecFramePlane.Find(field.Attributes, MSpecFramePlane.StuffTerminatorAttributeName);
                Ast.Attribute? verify = MSpecFramePlane.Find(field.Attributes, MSpecFramePlane.VerifyAttributeName);

                if (stuff is not null)
                {
                    if (field is not SimpleField stuffedField || !MSpecFramePlane.IsStuffedSegmentField(stuffedField))
                    {
                        errors.Add($"{where}: '{MSpecFramePlane.StuffAttributeName}' is only consumed on a complex-type "
                                   + "'[simple TypeName name …]' field — the engine stuffs a whole serialized byte run, so the "
                                   + "field must reference a [type]/[discriminatedType]/[dataIo], not a scalar or an array.");
                    }
                    else if (!types.TryGetValue(stuffedField.Type.ComplexTypeName!, out ComplexTypeDefinition? target))
                    {
                        errors.Add($"{where}: '{MSpecFramePlane.StuffAttributeName}' references type "
                                   + $"'{stuffedField.Type.ComplexTypeName}', which is not defined in this mspec file (or in the "
                                   + "files merged so far) — the engine would only fail at the first encode that reaches the field.");
                    }
                    else if (target is EnumDefinition)
                    {
                        errors.Add($"{where}: '{MSpecFramePlane.StuffAttributeName}' targets '{target.Name}', an [enum] type — "
                                   + "there is no field sequence to serialize. Reference a [type]/[discriminatedType]/[dataIo] "
                                   + "instead.");
                    }

                    if (!MSpecFramePlane.TryGetEscapeByte(stuff.Value, out _))
                    {
                        errors.Add($"{where}: '{MSpecFramePlane.StuffAttributeName}' must be an integer/hex literal in 1..255 "
                                   + "(e.g. stuff='0x10') — 0 cannot delimit anything, and a value above 255 is not a byte.");
                    }

                    if (stuffEnd is null)
                    {
                        errors.Add($"{where}: '{MSpecFramePlane.StuffAttributeName}' without "
                                   + $"'{MSpecFramePlane.StuffTerminatorAttributeName}' cannot be decoded — the read side has no "
                                   + "declared end for the segment. Add e.g. stuffTerminator='\"10 03\"'.");
                    }
                }

                if (stuffEnd is not null)
                {
                    if (stuff is null)
                    {
                        errors.Add($"{where}: '{MSpecFramePlane.StuffTerminatorAttributeName}' without "
                                   + $"'{MSpecFramePlane.StuffAttributeName}' declares the end of a segment that is never "
                                   + "un-stuffed — the attribute would be silently ignored, so it is rejected here.");
                    }

                    if (!MSpecFramePlane.TryGetStringLiteral(stuffEnd.Value, out string? endText))
                    {
                        errors.Add($"{where}: '{MSpecFramePlane.StuffTerminatorAttributeName}' must be a string literal of "
                                   + "space-separated hex bytes, e.g. stuffTerminator='\"10 03\"'.");
                    }
                    else if (!MSpecFramePlane.TryParseHexBytes(endText, out byte[] terminator))
                    {
                        errors.Add($"{where}: '{MSpecFramePlane.StuffTerminatorAttributeName}' = \"{endText}\" is not a "
                                   + "space-separated hex byte sequence (expected e.g. \"10 03\").");
                    }
                    else if (stuff is not null
                             && MSpecFramePlane.TryGetEscapeByte(stuff.Value, out byte escape)
                             && terminator.Length >= 2
                             && terminator[0] == escape
                             && terminator[1] == escape)
                    {
                        errors.Add($"{where}: '{MSpecFramePlane.StuffTerminatorAttributeName}' starts with the stuffed pair "
                                   + $"{escape:X2} {escape:X2} — the scanner skips stuffed pairs, so this terminator would never "
                                   + "be matched. Declare a terminator that is unambiguous on the wire.");
                    }
                }

                if (verify is not null)
                {
                    if (field is not ChecksumField)
                    {
                        errors.Add($"{where}: '{MSpecFramePlane.VerifyAttributeName}' is only consumed on a '[checksum …]' field "
                                   + "— no other field kind has a checksum to verify or skip.");
                    }

                    if (!MSpecFramePlane.TryGetBooleanLiteral(verify.Value, out _))
                    {
                        errors.Add($"{where}: '{MSpecFramePlane.VerifyAttributeName}' must be a boolean literal "
                                   + "(verify='true' / 'false').");
                    }
                }
            }
        }

        private static string ClosestFamilyName(string name)
        {
            string lowered = name.ToLowerInvariant();
            string best = MSpecFramePlane.AttributeFamily[0];
            int bestDistance = int.MaxValue;
            foreach (string familyName in MSpecFramePlane.AttributeFamily)
            {
                int distance = MSpecFramePlane.EditDistance(lowered, familyName.ToLowerInvariant());
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = familyName;
                }
            }

            return best;
        }

        private static string FieldNameOf(FieldDefinition field)
        {
            return field switch
            {
                SimpleField simple => simple.Name,
                ConstField constant => constant.Name,
                ArrayField array => array.Name,
                OptionalField optional => optional.Name,
                ImplicitField implicitField => implicitField.Name,
                ManualField manual => manual.Name,
                ManualArrayField manualArray => manualArray.Name,
                EnumField enumField => enumField.Name,
                DiscriminatorField discriminator => discriminator.Name,
                ChecksumField checksum => checksum.Name,
                _ => "<field>"
            };
        }

        private static IEnumerable<FieldDefinition> FieldsOf(ComplexTypeDefinition type)
        {
            switch (type)
            {
                case TypeDefinition simpleType:
                    return simpleType.Fields;
                case DiscriminatedTypeDefinition discriminated:
                    return discriminated.Fields.Concat(discriminated.Fields.OfType<TypeSwitchField>()
                        .SelectMany(ts => ts.Cases.SelectMany(c => c.Fields)));
                case DataIoDefinition dataIo:
                    return dataIo.TypeSwitch is null
                        ? []
                        : [dataIo.TypeSwitch, .. dataIo.TypeSwitch.Cases.SelectMany(c => c.Fields)];
                default:
                    return [];
            }
        }
    }
}
