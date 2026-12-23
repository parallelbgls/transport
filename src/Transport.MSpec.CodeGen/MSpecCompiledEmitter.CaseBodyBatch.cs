using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Transport.MSpec.Ast;
using MSpecAttribute = Transport.MSpec.Ast.Attribute;

namespace Transport.MSpec.CodeGen
{
    internal static partial class MSpecCompiledEmitter
    {
        private sealed partial class Emitter
        {
            private sealed class CaseBodyBatch
            {
                public List<TypeSwitchCase> Cases { get; } = new();

                public List<string> Bodies { get; } = new();

                /// <summary>判别式文本，顺序即 <c>if / else if</c> 链。</summary>
                public List<string> Conditions { get; } = new();

                /// <summary>第 i 条判据落到哪个案例（<see cref="Cases" /> 的下标）。</summary>
                public List<int> BranchToCase { get; } = new();

                public void AddCondition(string condition, TypeSwitchCase caseStmt)
                {
                    int index = -1;
                    for (int i = 0; i < Cases.Count; i++)
                    {
                        if (ReferenceEquals(Cases[i], caseStmt))
                        {
                            index = i;
                            break;
                        }
                    }

                    if (index < 0)
                    {
                        index = Cases.Count;
                        Cases.Add(caseStmt);
                    }

                    Conditions.Add(condition);
                    BranchToCase.Add(index);
                }

                public void Capture(Func<TypeSwitchCase, string> capture)
                {
                    foreach (TypeSwitchCase caseStmt in Cases)
                    {
                        Bodies.Add(capture(caseStmt));
                    }
                }
            }
        }
    }
}
