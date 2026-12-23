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
        private sealed class Sym
        {
            public Sym(string code, Flavor flavor, string? typeName = null, bool isParameter = false, ByteWindow? window = null)
            {
                Code = code;
                Flavor = flavor;
                TypeName = typeName;
                IsParameter = isParameter;
                Window = window;
            }

            public string Code { get; }

            public Flavor Flavor { get; }

            /// <summary>本符号是不是**方法形参**（类型实参）—— 与「字段/局部」区分，virtual 的名字回退只看后者。</summary>
            public bool IsParameter { get; }

            /// <summary>Dict → 语料类型名；List → 复杂元素类型名（标量元素为 null）。</summary>
            public string? TypeName { get; }

            /// <summary>
            ///     本符号若是一个**计数数组在窗口里的字节区间**，这里记着起点与长度的局部变量名。
            /// </summary>
            /// <remarks>
            ///     只给探针的 <c>STATIC_CALL(…, &lt;数组名&gt;)</c> 形态用：处理器要的是数组**元素值**，
            ///     而这些元素就是窗口里紧邻的一段连续字节 ⇒ 直接切片读，既不必物化 List，
            ///     也不多一次拷贝（零分配）。
            /// </remarks>
            public ByteWindow? Window { get; }
        }

        private readonly struct ByteWindow
        {
            public ByteWindow(string startCode, string countCode)
            {
                StartCode = startCode;
                CountCode = countCode;
            }

            public string StartCode { get; }

            public string CountCode { get; }
        }

        private sealed class ExResult
        {
            public ExResult(string code, Flavor flavor, string? typeName = null, bool isDouble = false)
            {
                Code = code;
                Flavor = flavor;
                TypeName = typeName;
                IsDouble = isDouble;
            }

            public string Code { get; }

            public Flavor Flavor { get; }

            public string? TypeName { get; }

            public bool IsDouble { get; }
        }

        private sealed class ByteOrderHelper
        {
            public ByteOrderHelper(string methodName, string order, ByteOrderRead? read, MSpecDataType? writeType)
                : this(methodName, order, read, writeType, null)
            {
            }

            public ByteOrderHelper(string methodName, string order, ByteOrderRead? read, MSpecDataType? writeType, string? orderExpr)
            {
                MethodName = methodName;
                Order = order;
                Read = read;
                WriteType = writeType;
                OrderExpr = orderExpr;
            }

            public string MethodName { get; }

            public string Order { get; }

            /// <summary>运行期序表达式（<c>null</c> = 生成期字面量序）。</summary>
            public string? OrderExpr { get; }

            public ByteOrderRead? Read { get; }

            public MSpecDataType? WriteType { get; }
        }

        private sealed class ByteOrderRead
        {
            public ByteOrderRead(string csType, string readExpr)
            {
                CsType = csType;
                ReadExpr = readExpr;
            }

            public string CsType { get; }

            public string ReadExpr { get; }
        }

        private sealed class Scope
        {
            private readonly List<Dictionary<string, Sym>> _frames = new();

            public Scope()
            {
                _frames.Add(new Dictionary<string, Sym>(StringComparer.Ordinal));
            }

            public void Push() => _frames.Add(new Dictionary<string, Sym>(StringComparer.Ordinal));

            public void Pop() => _frames.RemoveAt(_frames.Count - 1);

            public void Declare(string name, Sym sym) => _frames[^1][name] = sym;

            public Sym? Lookup(string name)
            {
                for (int i = _frames.Count - 1; i >= 0; i--)
                {
                    if (_frames[i].TryGetValue(name, out Sym? sym))
                    {
                        return sym;
                    }
                }

                return null;
            }
        }
    }
}
