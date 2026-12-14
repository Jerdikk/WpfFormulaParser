using System;
using System.Reflection.Emit;
using WpfFormulaParser;
using Xunit;

namespace WpfFormulaParser.Tests
{

    //namespace FormulaGridApp.Tests
    //{
        public class BytecodeFormulaCompilerTests
        {
            private readonly BytecodeFormulaCompiler _compiler = new();

            // TC-01: Приоритет операций, скобки и оптимизация Constant Folding
            [Fact]
            public void Compile_ConstantExpression_FoldsIntoSingleInstruction()
            {
                // Arrange
                string formula = "2 + 3 * (4 - 1) + sqrt(16) - sin(0)";

                // Act
                CompiledFormula compiled = _compiler.Compile(formula);
                double result = compiled.Evaluate();

                // Assert
                Assert.Equal(15.0, result, precision: 10);
                Assert.Empty(compiled.Variables);
                // Вся формула должна свернуться в одну единственную инструкцию PushConst
                Assert.Single(compiled.Bytecode);
                Assert.Equal(OpCode.PushConst, compiled.Bytecode[0].Code);
            }

            [Fact]
            public void Compile_MixedConstantAndVariable_FoldsOnlyConstants()
            {
                // (2 * 3 + sqrt(16)) должно свернуться в 10, а умножение на x остаться
                CompiledFormula compiled = _compiler.Compile("(2 * 3 + sqrt(16)) * x");

                Assert.Equal(3, compiled.Bytecode.Length); // PushConst(10), PushVar(0), Mul
                Assert.Equal(10.0, compiled.Bytecode[0].Value, precision: 10);
                Assert.Equal(50.0, compiled.Evaluate(5.0), precision: 10);
            }

            // TC-02: Обработка унарного минуса в разных позициях
            [Theory]
            [InlineData("-x", new[] { 5.0 }, -5.0)]
            [InlineData("-(a + b)", new[] { 3.0, 4.0 }, -7.0)]
            [InlineData("2 * -x", new[] { 4.0 }, -8.0)]
            [InlineData("--x", new[] { 6.0 }, 6.0)]
            public void Evaluate_UnaryMinus_CalculatesCorrectly(string formula, double[] args, double expected)
            {
                CompiledFormula compiled = _compiler.Compile(formula);
                double result = compiled.Evaluate(args);

                Assert.Equal(expected, result, precision: 10);
            }

            // TC-03: Деление на ноль при выполнении и при компиляции
            [Fact]
            public void Evaluate_DivisionByZeroAtRuntime_ThrowsDivideByZeroException()
            {
                CompiledFormula compiled = _compiler.Compile("a / b");

                Assert.Throws<DivideByZeroException>(() => compiled.Evaluate(10.0, 0.0));
            }

            [Fact]
            public void Compile_DivisionByConstantZero_ThrowsDivideByZeroExceptionDuringFolding()
            {
                // Constant Folding должен поймать деление на ноль еще на этапе компиляции
                Assert.Throws<DivideByZeroException>(() => _compiler.Compile("10 / (2 - 2)"));
            }

            // TC-04: Дробные числа с точкой и ошибка при использовании запятой вне pow()
            [Theory]
            [InlineData("0.5 * x + .25", 4.0, 2.25)]
            [InlineData("1.5 * 2.0", 0.0, 3.0)]
            public void Evaluate_DecimalNumbersWithDot_CalculatesCorrectly(string formula, double x, double expected)
            {
                CompiledFormula compiled = _compiler.Compile(formula);
                double result = compiled.Variables.Count > 0 ? compiled.Evaluate(x) : compiled.Evaluate();

                Assert.Equal(expected, result, precision: 10);
            }

            [Fact]
            public void Compile_DecimalWithComma_ThrowsException()
            {
                Assert.Throws<Exception>(() => _compiler.Compile("0,5 * x"));
            }

            // TC-05: Регистронезависимость и порядок авто-регистрации переменных
            [Fact]
            public void Compile_MixedCaseVariablesAndFunctions_NormalizesAndDeduplicates()
            {
                string formula = "SIN(a * X) + Pow(B, 2) + A";
                CompiledFormula compiled = _compiler.Compile(formula);

                // Переменная 'a' встретилась дважды в разном регистре, должна быть зарегистрирована 1 раз
                Assert.Equal(new[] { "a", "x", "b" }, compiled.Variables);

                // a = 0, x = 10, b = 3 -> sin(0) + 3^2 + 0 = 9
                double result = compiled.Evaluate(0.0, 10.0, 3.0);
                Assert.Equal(9.0, result, precision: 10);
            }

        // TC-06: Глубокая вложенность больше 64 элементов теперь вычисляется без ошибок
        [Fact]
        public void Evaluate_DepthExceeding64_CalculatesCorrectlyWithoutStackOverflow()
        {
            int depth = 200;
            string formula = "x";
            for (int i = 0; i < depth; i++)
            {
                formula = "(1 + " + formula + ")";
            }

            CompiledFormula compiled = _compiler.Compile(formula);

            // Проверяем, что компилятор точно определил требуемую глубину (201 элемент)
            Assert.Equal(201, compiled.MaxStackDepth);

            // Проверяем корректность результата: 200 единиц + x (где x = 5) = 205
            double result = compiled.Evaluate(5.0);
            Assert.Equal(205.0, result, precision: 10);
        }

        // TC-07: Синтаксические ошибки (незакрытые скобки, неизвестные функции, лишние операторы)
        [Theory]
            [InlineData("(a + b * x")]           // Незакрытая скобка
            [InlineData("a + b) * x")]           // Лишняя закрывающая скобка
            [InlineData("a + * b")]              // Два оператора подряд
            [InlineData("unknownFunc(x)")]       // Несуществующая функция
            [InlineData("pow(x)")]               // Недостаточно аргументов у pow
            [InlineData("")]                     // Пустая строка
            public void Compile_InvalidSyntax_ThrowsException(string invalidFormula)
            {
                Assert.Throws<Exception>(() => _compiler.Compile(invalidFormula));
            }

            // TC-08: Неявное умножение не поддерживается
            [Theory]
            [InlineData("2x")]
            [InlineData("2(x + 1)")]
            [InlineData("(a + b)(x - 1)")]
            public void Compile_ImplicitMultiplication_ThrowsException(string formula)
            {
                Assert.Throws<Exception>(() => _compiler.Compile(formula));
            }

            // Дополнительный тест: передача меньшего количества аргументов, чем требует формула
            [Fact]
            public void Evaluate_InsufficientArguments_ThrowsArgumentException()
            {
                CompiledFormula compiled = _compiler.Compile("a * x + b"); // Требует 3 переменные

                Assert.Throws<ArgumentException>(() => compiled.Evaluate(1.0, 2.0));
            }
        }
    }

//}
