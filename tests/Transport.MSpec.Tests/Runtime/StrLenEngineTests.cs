using System.Reflection;
using Transport.MSpec.Ast;
using Transport.MSpec.Parser;
using Transport.MSpec.Runtime;
using Xunit;

namespace Transport.MSpec.Tests.Runtime
{
    /// <summary>
    /// engine capability: <c>STR_LEN(str)</c> expression function.
    /// Upstream reference: plc4x v1.0.0 spi/utils StaticHelper.java L103-112 —
    /// null → 0; PlcValue → getString().length(); else toString().length().
    /// Semantics locked here: character count (NOT UTF-8 byte count), per
    /// Java String.length().
    /// </summary>
    public class StrLenEngineTests
    {

        private static long EvalStrLen(string expression, Dictionary<string, object> vars)
        {
            Expression expr = new ExpressionStringParser().Parse(expression);
            MSpecExpressionEvaluator evaluator = new MSpecExpressionEvaluator(vars);
            return evaluator.EvaluateAsLong(expr);
        }

        [Fact]
        public void StrLen_NullLiteral_ReturnsZero()
        {
            Assert.Equal(0L, EvalStrLen("STR_LEN(null)", new Dictionary<string, object>()));
        }

        [Fact]
        public void StrLen_MissingVariable_ReturnsZero()
        {
            Assert.Equal(0L, EvalStrLen("STR_LEN(comment)", new Dictionary<string, object> { ["comment"] = null! }));
        }

        [Fact]
        public void StrLen_EmptyString_ReturnsZero()
        {
            Assert.Equal(0L, EvalStrLen("STR_LEN(name)", new Dictionary<string, object> { ["name"] = "" }));
        }

        [Fact]
        public void StrLen_AsciiString_ReturnsCharCount()
        {
            Assert.Equal(5L, EvalStrLen("STR_LEN(name)", new Dictionary<string, object> { ["name"] = "Hello" }));
        }

        [Fact]
        public void StrLen_ChineseString_ReturnsCharCountNotByteCount()
        {
            Assert.Equal(4L, EvalStrLen("STR_LEN(text)", new Dictionary<string, object> { ["text"] = "中文测试" }));
        }

        [Fact]
        public void StrLen_NonStringScalar_UsesToStringLength()
        {
            Assert.Equal(5L, EvalStrLen("STR_LEN(n)", new Dictionary<string, object> { ["n"] = 12345L }));
        }

        [Fact]
        public void StrLen_PlusOne_TerminatorSemantics()
        {
            Assert.Equal(6L, EvalStrLen("STR_LEN(text) + 1", new Dictionary<string, object> { ["text"] = "hello" }));
        }

    }
}
