using Antlr4.Runtime;
using Antlr4.Runtime.Tree;
using Transport.MSpec.Ast;
using Transport.MSpec.Generated;
using GeneratedLexer = Transport.MSpec.Generated.MSpecLexer;
using GeneratedParser = Transport.MSpec.Generated.MSpecParser;

namespace Transport.MSpec.Parser
{
    /// <summary>
    /// The single production mspec parser (the
    /// hand-written lexer/parser were deleted once the differential pass
    /// proved node-for-node AST equality on the full corpus). ANTLR-driven
    /// (upstream <c>MessageFormatParser</c> parity, Transport flavor): runs the
    /// upstream MSpec.g4 grammar through the ANTLR runtime and maps the parse
    /// tree onto Transport's existing <see cref="MSpecFile"/> AST so the engine,
    /// the merge logic and every consumer stay untouched.
    ///
    /// Transport deviations from upstream semantics: no
    /// TypeContext/consumer indirection — type references stay as names and the
    /// engine resolves them lazily at decode/encode time.
    ///
    /// Documented shape decisions (differential adjudications):
    ///  - wildcard cases: the hand-written parser adds a <see cref="WildcardExpression"/>
    ///    to <c>DiscriminatorValues</c> in addition to <c>HasWildcard</c>; replicated
    ///    because the runtime engine consumes that shape.
    ///  - batchSet attributes: merged into the contained fields (upstream
    ///    enterBatchSetDefinition parity). The earlier hand-written
    ///    parser dropped them; that deviation is overturned — type-level and
    ///    batchSet-level attributes now flow to fields through a scope stack,
    ///    field-local attributes winning per name (upstream getCuratedAttributes).
    /// </summary>
    public class MSpecParser
    {
        /// <summary>
        /// Parse one mspec source into a fresh <see cref="MSpecFile"/>.
        /// </summary>
        public MSpecFile Parse(string source)
        {
            return ParseAndMerge(source, null);
        }

        /// <summary>
        /// Incremental multi-file parse — mirroring upstream
        /// <c>MessageFormatParser.parse(stream, existingTypeContext)</c> semantics.
        /// Transport flavor: AST-level union with duplicate detection (engine
        /// resolves lazily, no consumers to carry across files).
        /// </summary>
        public MSpecFile ParseAndMerge(
            string source,
            MSpecFile? existing = null,
            Func<ComplexTypeDefinition, ComplexTypeDefinition, bool>? equivalentDuplicateType = null)
        {
            MSpecFile incoming = ParseSingle(source);
            if (existing is null)
            {
                MSpecFramePlaneValidator.Validate(incoming);
                return incoming;
            }

            MSpecFile merged = new MSpecFile
            {
                Constants = MergeConstants(existing.Constants, incoming.Constants),
                Globals = new List<FieldDefinition>(existing.Globals),
                Context = new List<FieldDefinition>(existing.Context),
                Types = new List<ComplexTypeDefinition>(existing.Types)
            };

            merged.Globals.AddRange(incoming.Globals);
            merged.Context.AddRange(incoming.Context);

            AppendTypes(merged.Types, incoming.Types, equivalentDuplicateType);

            MSpecFramePlaneValidator.Validate(merged);
            return merged;
        }

        /// <summary>
        /// Convenience wrapper: parse and merge multiple mspec sources in order.
        /// </summary>
        public MSpecFile ParseAll(params string[] sources) => ParseAll(sources, null);

        /// <summary>
        ///     多份语料按顺序合并解析，并允许调用方给出「同名类型是否同构」的判据。
        /// </summary>
        /// <remarks>
        ///     一个工程挂多份语料时（同一家族的多个面各一份文件），同名类型的处理不能靠「后解析的覆盖先解析的」：
        ///     那会让某个面悄悄用上别人的语法。<paramref name="equivalentDuplicateType"/> 返回 true 才视为
        ///     同一类型、保留首次出现者；返回 false 或不给委托时仍按历史行为抛
        ///     <see cref="MSpecParseException"/>。
        /// </remarks>
        /// <param name="sources">按合并顺序给出的语料文本。</param>
        /// <param name="equivalentDuplicateType">同名同构判据（见 <see cref="MSpecTypeShapeComparer"/>）。</param>
        /// <exception cref="ArgumentNullException"><paramref name="sources"/> 为 <c>null</c>。</exception>
        /// <exception cref="ArgumentException"><paramref name="sources"/> 为空。</exception>
        /// <exception cref="MSpecParseException">遇到同名但不同构的类型。</exception>
        public MSpecFile ParseAll(
            IReadOnlyList<string> sources,
            Func<ComplexTypeDefinition, ComplexTypeDefinition, bool>? equivalentDuplicateType)
        {
            if (sources is null)
            {
                throw new ArgumentNullException(nameof(sources));
            }

            if (sources.Count == 0)
            {
                throw new ArgumentException("At least one mspec source is required.", nameof(sources));
            }

            MSpecFile? merged = null;
            foreach (string source in sources)
            {
                merged = ParseAndMerge(source, merged, equivalentDuplicateType);
            }

            return merged!;
        }

        /// <summary>
        /// Parse a single mspec expression string WITH outer ticks, e.g.
        /// <c>'CAST(parameter, "TypeName").field'</c> → <see cref="CastExpression"/> +
        /// <see cref="FieldAccessExpression"/>. Hand-written API contract kept:
        /// missing ticks throw <see cref="MSpecParseException"/>. The inner
        /// expression is delegated to <see cref="ExpressionStringParser"/>
        /// (upstream's getExprString strips the ticks the same way).
        /// </summary>
        public Expression ParseExpressionString(string expressionSource)
        {
            if (expressionSource.Length < 2 || expressionSource[0] != '\'' || expressionSource[^1] != '\'')
            {
                throw new MSpecParseException($"Expression string must be enclosed in ticks, got: {Truncate(expressionSource)}");
            }

            return new ExpressionStringParser().Parse(expressionSource[1..^1]);
        }

        private static string Truncate(string s) => s.Length > 40 ? s[..40] + "…" : s;

        private MSpecFile ParseSingle(string source)
        {
            GeneratedLexer lexer = new GeneratedLexer(CharStreams.fromString(source));
            lexer.RemoveErrorListeners();
            lexer.AddErrorListener(ThrowingLexerErrorListener.Instance);

            CommonTokenStream tokens = new CommonTokenStream(lexer);

            GeneratedParser parser = new GeneratedParser(tokens);
            parser.RemoveErrorListeners();
            parser.AddErrorListener(ThrowingParserErrorListener.Instance);

            GeneratedParser.FileContext tree = parser.file();
            return new FileMapper().Map(tree);
        }


        private static ConstantsDefinition? MergeConstants(ConstantsDefinition? existing, ConstantsDefinition? incoming)
        {
            if (existing is null)
            {
                return incoming;
            }

            if (incoming is null)
            {
                return existing;
            }

            ConstantsDefinition merged = new ConstantsDefinition
            {
                Constants = new List<ConstField>(existing.Constants)
            };

            AppendNamed(merged.Constants, incoming.Constants, c => c.Name, "constant");

            return merged;
        }

        private static void AppendTypes(
            List<ComplexTypeDefinition> target,
            List<ComplexTypeDefinition> incoming,
            Func<ComplexTypeDefinition, ComplexTypeDefinition, bool>? equivalentDuplicateType)
        {
            if (equivalentDuplicateType is null)
            {
                AppendNamed(target, incoming, t => t.Name, "type");
                return;
            }

            Dictionary<string, ComplexTypeDefinition> seen = new(StringComparer.Ordinal);
            foreach (ComplexTypeDefinition item in target)
            {
                seen[item.Name] = item;
            }

            foreach (ComplexTypeDefinition item in incoming)
            {
                if (seen.TryGetValue(item.Name, out ComplexTypeDefinition? kept))
                {
                    if (equivalentDuplicateType(kept, item))
                    {
                        continue;
                    }

                    throw new MSpecParseException($"Duplicate type definition '{item.Name}' during ParseAndMerge");
                }

                seen[item.Name] = item;
                target.Add(item);
            }
        }

        private static void AppendNamed<T>(List<T> target, List<T> incoming, Func<T, string> nameSelector, string kind)
        {
            HashSet<string> seen = new HashSet<string>(target.Select(nameSelector), StringComparer.Ordinal);
            foreach (T item in incoming)
            {
                if (!seen.Add(nameSelector(item)))
                {
                    throw new MSpecParseException($"Duplicate {kind} definition '{nameSelector(item)}' during ParseAndMerge");
                }

                target.Add(item);
            }
        }


        private sealed class FileMapper
        {
            private readonly ExpressionStringParser _expressionParser = new();

            private readonly Stack<List<Ast.Attribute>> _attributeScopes = new();

            private List<Ast.Attribute> CuratedAttributes(List<Ast.Attribute> fieldOwn)
            {
                if (_attributeScopes.Count == 0 || _attributeScopes.Peek().Count == 0)
                {
                    return fieldOwn;
                }

                List<Ast.Attribute> scope = _attributeScopes.Peek();
                if (fieldOwn.Count == 0)
                {
                    return new List<Ast.Attribute>(scope);
                }

                List<Ast.Attribute> merged = new List<Ast.Attribute>(scope);
                foreach (Ast.Attribute own in fieldOwn)
                {
                    merged.RemoveAll(a => a.Name == own.Name);
                    merged.Add(own);
                }

                return merged;
            }

            public MSpecFile Map(GeneratedParser.FileContext file)
            {
                MSpecFile result = new MSpecFile();

                if (file.contantsDefinition() is { } constantsContext)
                {
                    result.Constants = MapConstants(constantsContext);
                }

                if (file.globalsDefinition() is { } globalsContext)
                {
                    foreach (GeneratedParser.FieldDefinitionContext fieldContext in globalsContext.fieldDefinition())
                    {
                        result.Globals.Add(MapFieldDefinition(fieldContext));
                    }
                }

                if (file.contextDefintion() is { } contextContext)
                {
                    foreach (GeneratedParser.FieldDefinitionContext fieldContext in contextContext.fieldDefinition())
                    {
                        result.Context.Add(MapFieldDefinition(fieldContext));
                    }
                }

                foreach (GeneratedParser.ComplexTypeDefinitionContext typeContext in file.complexTypeDefinition())
                {
                    result.Types.Add(MapComplexType(typeContext.complexType()));
                }

                return result;
            }

            private ConstantsDefinition MapConstants(GeneratedParser.ContantsDefinitionContext context)
            {
                ConstantsDefinition constants = new ConstantsDefinition();
                foreach (GeneratedParser.ConstFieldContext constContext in context.constField())
                {
                    constants.Constants.Add(MapConstField(constContext));
                }

                return constants;
            }

            private ComplexTypeDefinition MapComplexType(GeneratedParser.ComplexTypeContext context)
            {
                string name = context.name.GetText();
                List<Argument> parameters = context.@params is not null
                    ? MapArgumentList(context.@params)
                    : [];
                List<Ast.Attribute> attributes = MapAttributeList(context.attributes);

                _attributeScopes.Push(attributes);
                try
                {
                    if (context.TYPE() is not null)
                    {
                        return new TypeDefinition
                        {
                            Name = name,
                            Parameters = parameters,
                            Attributes = attributes,
                            Fields = MapTypeBodyFields(context)
                        };
                    }

                    if (context.DISCRIMINATEDTYPE() is not null)
                    {
                        return new DiscriminatedTypeDefinition
                        {
                            Name = name,
                            Parameters = parameters,
                            Attributes = attributes,
                            Fields = MapTypeBodyFields(context)
                        };
                    }

                    if (context.ENUM() is not null)
                    {
                        EnumDefinition enumDefinition = new EnumDefinition
                        {
                            Name = name,
                            BaseType = context.type is not null ? MapDataType(context.type) : null,
                            Parameters = parameters,
                            Attributes = attributes
                        };

                        foreach (GeneratedParser.EnumValueDefinitionContext valueContext in context.enumValueDefinition())
                        {
                            enumDefinition.Values.Add(MapEnumValue(valueContext));
                        }

                        return enumDefinition;
                    }

                    DataIoDefinition dataIo = new DataIoDefinition
                    {
                        Name = name,
                        Parameters = parameters,
                        Attributes = attributes
                    };

                    GeneratedParser.DataIoDefinitionContext body = context.dataIoDefinition();
                    dataIo.TypeSwitch = MapTypeSwitchField(body.typeSwitchField());

                    if (body.@params is not null)
                    {
                        dataIo.TypeSwitch!.Discriminators.Clear();
                        foreach (Expression expression in MapMultipleExpressions(body.@params))
                        {
                            if (expression is IdentifierExpression identifier)
                            {
                                dataIo.TypeSwitch.Discriminators.Add(new VariableLiteral { Name = identifier.Name });
                            }
                        }
                    }

                    return dataIo;
                }
                finally
                {
                    _attributeScopes.Pop();
                }
            }

            private List<FieldDefinition> MapTypeBodyFields(GeneratedParser.ComplexTypeContext context)
            {
                List<FieldDefinition> fields = [];
                foreach (IParseTree child in context.children ?? [])
                {
                    if (child is GeneratedParser.FieldDefinitionContext fieldContext)
                    {
                        fields.Add(MapFieldDefinition(fieldContext));
                    }
                    else if (child is GeneratedParser.BatchSetDefinitionContext batchSetContext)
                    {
                        fields.AddRange(MapBatchSetFields(batchSetContext));
                    }
                }

                return fields;
            }

            private List<FieldDefinition> MapBatchSetFields(GeneratedParser.BatchSetDefinitionContext batchSetContext)
            {
                List<Ast.Attribute> batchScope = CuratedAttributes(MapAttributeList(batchSetContext.attributes));

                _attributeScopes.Push(batchScope);
                try
                {
                    List<FieldDefinition> fields = [];
                    foreach (IParseTree child in batchSetContext.children ?? [])
                    {
                        if (child is GeneratedParser.FieldDefinitionContext fieldContext)
                        {
                            fields.Add(MapFieldDefinition(fieldContext));
                        }
                        else if (child is GeneratedParser.BatchSetDefinitionContext nested)
                        {
                            fields.AddRange(MapBatchSetFields(nested));
                        }
                    }

                    return fields;
                }
                finally
                {
                    _attributeScopes.Pop();
                }
            }

            private EnumValue MapEnumValue(GeneratedParser.EnumValueDefinitionContext context)
            {
                EnumValue value = new EnumValue();

                if (context.valueExpression is not null)
                {
                    value.ValueExpression = MapExpression(context.valueExpression);
                }

                if (context.name is not null)
                {
                    value.Name = context.name.Text;
                }

                if (context.constantValueExpressions is not null)
                {
                    value.ConstantValueExpressions = MapMultipleExpressions(context.constantValueExpressions);
                }

                return value;
            }

            private FieldDefinition MapFieldDefinition(GeneratedParser.FieldDefinitionContext context)
            {
                FieldDefinition field = MapField(context.field());
                field.Attributes = CuratedAttributes(MapAttributeList(context.attributes));
                return field;
            }

            private FieldDefinition MapField(GeneratedParser.FieldContext context)
            {
                if (context.abstractField() is { } abstractField)
                {
                    return new AbstractField { Type = MapTypeReference(abstractField.type), Name = abstractField.name.GetText() };
                }

                if (context.arrayField() is { } arrayField)
                {
                    return new ArrayField
                    {
                        Type = MapTypeReference(arrayField.type),
                        Name = arrayField.name.GetText(),
                        LoopType = arrayField.loopType.Text,
                        LoopExpression = MapExpression(arrayField.loopExpression)
                    };
                }

                if (context.assertField() is { } assertField)
                {
                    return new AssertField
                    {
                        Type = MapTypeReference(assertField.type),
                        Name = assertField.name.GetText(),
                        Condition = MapExpression(assertField.condition)
                    };
                }

                if (context.checksumField() is { } checksumField)
                {
                    return new ChecksumField
                    {
                        Type = MapDataType(checksumField.type),
                        Name = checksumField.name.GetText(),
                        ChecksumExpression = MapExpression(checksumField.checksumExpression)
                    };
                }

                if (context.constField() is { } constField)
                {
                    return MapConstField(constField);
                }

                if (context.discriminatorField() is { } discriminatorField)
                {
                    return new DiscriminatorField
                    {
                        Type = MapTypeReference(discriminatorField.type),
                        Name = discriminatorField.name.GetText()
                    };
                }

                if (context.enumField() is { } enumField)
                {
                    return new EnumField
                    {
                        Type = MapTypeReference(enumField.type),
                        Name = enumField.name.GetText(),
                        FieldName = enumField.fieldName.GetText()
                    };
                }

                if (context.implicitField() is { } implicitField)
                {
                    return new ImplicitField
                    {
                        Type = MapDataType(implicitField.type),
                        Name = implicitField.name.GetText(),
                        SerializeExpression = MapExpression(implicitField.serializeExpression)
                    };
                }

                if (context.manualArrayField() is { } manualArrayField)
                {
                    return new ManualArrayField
                    {
                        Type = MapTypeReference(manualArrayField.type),
                        Name = manualArrayField.name.GetText(),
                        LoopType = manualArrayField.loopType.Text,
                        LoopExpression = MapExpression(manualArrayField.loopExpression),
                        ParseExpression = MapExpression(manualArrayField.parseExpression),
                        SerializeExpression = MapExpression(manualArrayField.serializeExpression),
                        LengthExpression = MapExpression(manualArrayField.lengthExpression)
                    };
                }

                if (context.manualField() is { } manualField)
                {
                    return new ManualField
                    {
                        Type = MapTypeReference(manualField.type),
                        Name = manualField.name.GetText(),
                        ParseExpression = MapExpression(manualField.parseExpression),
                        SerializeExpression = MapExpression(manualField.serializeExpression),
                        LengthExpression = MapExpression(manualField.lengthExpression)
                    };
                }

                if (context.optionalField() is { } optionalField)
                {
                    return new OptionalField
                    {
                        Type = MapTypeReference(optionalField.type),
                        Name = optionalField.name.GetText(),
                        Condition = optionalField.condition is not null ? MapExpression(optionalField.condition) : null
                    };
                }

                if (context.paddingField() is { } paddingField)
                {
                    return new PaddingField
                    {
                        Type = MapDataType(paddingField.type),
                        Name = paddingField.name.GetText(),
                        PaddingValue = MapExpression(paddingField.paddingValue),
                        TimesPadding = MapExpression(paddingField.timesPadding)
                    };
                }

                if (context.peekField() is { } peekField)
                {
                    return new PeekField
                    {
                        Type = MapTypeReference(peekField.type),
                        Name = peekField.name.GetText(),
                        Offset = peekField.offset is not null ? MapExpression(peekField.offset) : null
                    };
                }

                if (context.reservedField() is { } reservedField)
                {
                    return new ReservedField
                    {
                        Type = MapDataType(reservedField.type),
                        Expected = MapExpression(reservedField.expected)
                    };
                }

                if (context.simpleField() is { } simpleField)
                {
                    return new SimpleField
                    {
                        Type = MapTypeReference(simpleField.type),
                        Name = simpleField.name.GetText()
                    };
                }

                if (context.stateField() is { } stateField)
                {
                    return new StateField { Name = stateField.name.GetText() };
                }

                if (context.typeSwitchField() is { } typeSwitchField)
                {
                    return MapTypeSwitchField(typeSwitchField);
                }

                if (context.unknownField() is { } unknownField)
                {
                    return new UnknownField { Type = MapDataType(unknownField.type) };
                }

                if (context.validationField() is { } validationField)
                {
                    ValidationField validation = new ValidationField
                    {
                        ValidationExpression = MapExpression(validationField.validationExpression)
                    };

                    if (validationField.description is not null)
                    {
                        string text = validationField.description.Text;
                        validation.Description = text.Length >= 2 ? text[1..^1] : text;
                    }

                    if (validationField.shouldFail is not null)
                    {
                        validation.ShouldFail = validationField.shouldFail.Text == "true";
                    }

                    return validation;
                }

                if (context.virtualField() is { } virtualField)
                {
                    return new VirtualField
                    {
                        Type = MapTypeReference(virtualField.type),
                        Name = virtualField.name.GetText(),
                        ValueExpression = MapExpression(virtualField.valueExpression)
                    };
                }

                throw new MSpecParseException("Unknown field kind in mspec parse tree");
            }

            private ConstField MapConstField(GeneratedParser.ConstFieldContext context)
            {
                return new ConstField
                {
                    Type = MapTypeReference(context.type),
                    Name = context.name.GetText(),
                    Expected = MapValueLiteral(context.expected)
                };
            }

            private TypeSwitchField MapTypeSwitchField(GeneratedParser.TypeSwitchFieldContext context)
            {
                TypeSwitchField field = new TypeSwitchField();

                foreach (GeneratedParser.VariableLiteralContext literalContext in context.discriminators.variableLiteral())
                {
                    field.Discriminators.Add(MapVariableLiteral(literalContext));
                }

                foreach (GeneratedParser.CaseStatementContext caseContext in context.caseStatement())
                {
                    field.Cases.Add(MapCaseStatement(caseContext));
                }

                return field;
            }

            private TypeSwitchCase MapCaseStatement(GeneratedParser.CaseStatementContext context)
            {
                TypeSwitchCase caseStatement = new TypeSwitchCase
                {
                    HasWildcard = context.nameWildcard is not null
                };

                if (context.discriminatorValues is not null)
                {
                    caseStatement.DiscriminatorValues = MapMultipleExpressions(context.discriminatorValues);
                }

                if (context.nameWildcard is not null && context.discriminatorValues is null)
                {
                    caseStatement.DiscriminatorValues.Add(new WildcardExpression());
                }

                if (context.name is not null)
                {
                    caseStatement.Name = context.name.Text;
                }

                if (context.@params is not null)
                {
                    caseStatement.Parameters = MapArgumentList(context.@params);
                }

                foreach (IParseTree child in context.children ?? [])
                {
                    if (child is GeneratedParser.FieldDefinitionContext fieldContext)
                    {
                        caseStatement.Fields.Add(MapFieldDefinition(fieldContext));
                    }
                    else if (child is GeneratedParser.BatchSetDefinitionContext batchSetContext)
                    {
                        caseStatement.Fields.AddRange(MapBatchSetFields(batchSetContext));
                    }
                }

                return caseStatement;
            }

            private TypeReference MapTypeReference(GeneratedParser.TypeReferenceContext context)
            {
                if (context.simpleTypeReference is not null)
                {
                    return new TypeReference { DataType = MapDataType(context.simpleTypeReference) };
                }

                TypeReference typeReference = new TypeReference
                {
                    ComplexTypeName = context.complexTypeReference.Text
                };

                if (context.@params is not null)
                {
                    typeReference.Parameters = MapMultipleExpressions(context.@params);
                }

                return typeReference;
            }

            private MSpecDataType MapDataType(GeneratedParser.DataTypeContext context)
            {
                MSpecDataType dataType = new MSpecDataType
                {
                    Base = context.@base.Text
                };

                if (context.size is not null)
                {
                    dataType.Size = int.Parse(context.size.Text);
                }

                if (context.length is not null)
                {
                    dataType.LengthExpression = MapExpression(context.length);
                }

                return dataType;
            }

            private List<Ast.Attribute> MapAttributeList(GeneratedParser.AttributeListContext? context)
            {
                List<Ast.Attribute> attributes = [];
                if (context is null)
                {
                    return attributes;
                }

                foreach (GeneratedParser.AttributeContext attributeContext in context.attribute())
                {
                    attributes.Add(new Ast.Attribute
                    {
                        Name = attributeContext.name.Text,
                        Value = MapExpression(attributeContext.value)
                    });
                }

                return attributes;
            }

            private List<Argument> MapArgumentList(GeneratedParser.ArgumentListContext context)
            {
                List<Argument> arguments = [];
                foreach (GeneratedParser.ArgumentContext argumentContext in context.argument())
                {
                    arguments.Add(new Argument
                    {
                        Type = MapTypeReference(argumentContext.type),
                        Name = argumentContext.name.GetText()
                    });
                }

                return arguments;
            }

            private List<Expression> MapMultipleExpressions(GeneratedParser.MultipleExpressionsContext context)
            {
                return context.expression().Select(MapExpression).ToList();
            }

            private Expression MapExpression(GeneratedParser.ExpressionContext context)
            {
                if (context.ASTERISK() is not null)
                {
                    return new WildcardExpression();
                }

                return _expressionParser.Parse(context.expr.GetText());
            }

            private Expression MapValueLiteral(GeneratedParser.ValueLiteralContext context)
            {
                return _expressionParser.Parse(context.GetText());
            }

            private VariableLiteral MapVariableLiteral(GeneratedParser.VariableLiteralContext context)
            {
                VariableLiteral literal = new VariableLiteral();
                FlattenVariableLiteral(context, literal, false);
                return literal;
            }

            private static void FlattenVariableLiteral(GeneratedParser.VariableLiteralContext context, VariableLiteral literal, bool tail)
            {
                if (context.IDENTIFIER_LITERAL() is not null && context.variableLiteral() is not null)
                {
                    if (tail)
                    {
                        literal.Path.Add(context.IDENTIFIER_LITERAL().GetText());
                    }
                    else
                    {
                        literal.Name = context.IDENTIFIER_LITERAL().GetText();
                    }

                    FlattenVariableLiteral(context.variableLiteral(), literal, true);
                    return;
                }

                if (context.variableLiteral() is not null)
                {
                    FlattenVariableLiteral(context.variableLiteral(), literal, tail);
                    foreach (IToken token in context.INTEGER_LITERAL())
                    {
                        literal.Indices.Add(int.Parse(token.Text));
                    }

                    return;
                }

                if (tail)
                {
                    literal.Path.Add(context.IDENTIFIER_LITERAL().GetText());
                }
                else
                {
                    literal.Name = context.IDENTIFIER_LITERAL().GetText();
                }
            }
        }

        private sealed class ThrowingLexerErrorListener : IAntlrErrorListener<int>
        {
            public static readonly ThrowingLexerErrorListener Instance = new();

            public void SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e)
            {
                throw new MSpecParseException($"mspec lex error at {line}:{charPositionInLine} — {msg}");
            }
        }

        private sealed class ThrowingParserErrorListener : BaseErrorListener
        {
            public static readonly ThrowingParserErrorListener Instance = new();

            public override void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e)
            {
                throw new MSpecParseException($"mspec parse error at {line}:{charPositionInLine} — {msg}");
            }
        }
    }
}
