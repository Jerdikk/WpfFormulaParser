using System;
using System.Collections.Generic;
using System.Globalization;
namespace WpfFormulaParser
{
    public enum OpCode : byte
    {
        PushConst, PushVar,
        Add, Sub, Mul, Div, Neg,
        Sin, Cos, Sqrt, Pow // Новые инструкции для функций
    }

    public readonly struct Instruction
    {
        public readonly OpCode Code;
        public readonly double Value;
        public readonly int VarIndex;

        public Instruction(OpCode code, double value = 0, int varIndex = 0)
        {
            Code = code;
            Value = value;
            VarIndex = varIndex;
        }
    }

    // Класс-обертка для хранения готового байт-кода и списка найденных переменных
    public class CompiledFormula
    {
        public Instruction[] Bytecode { get; }
        public IReadOnlyList<string> Variables { get; }

        // Точная максимальная глубина стека, вычисленная при компиляции
        public int MaxStackDepth { get; }

        public CompiledFormula(Instruction[] bytecode, IReadOnlyList<string> variables, int maxStackDepth)
        {
            Bytecode = bytecode;
            Variables = variables;
            MaxStackDepth = maxStackDepth;
        }

        public double Evaluate(params double[] vars)
        {
            if (vars.Length < Variables.Count)
                throw new ArgumentException($"Ожидалось переменных: {Variables.Count}, передано: {vars.Length}");

            // Гибридный стек:
            // До 64 элементов — на стеке потока (Zero Allocation).
            // Свыше 64 — динамический массив точного размера (без риска IndexOutOfRangeException).
            Span<double> stack = MaxStackDepth <= 64
                ? stackalloc double[64]
                : new double[MaxStackDepth];

            int sp = 0;

            for (int i = 0; i < Bytecode.Length; i++)
            {
                ref readonly var instr = ref Bytecode[i];
                switch (instr.Code)
                {
                    case OpCode.PushConst: stack[sp++] = instr.Value; break;
                    case OpCode.PushVar: stack[sp++] = vars[instr.VarIndex]; break;
                    case OpCode.Add: sp--; stack[sp - 1] += stack[sp]; break;
                    case OpCode.Sub: sp--; stack[sp - 1] -= stack[sp]; break;
                    case OpCode.Mul: sp--; stack[sp - 1] *= stack[sp]; break;
                    case OpCode.Div:
                        sp--;
                        if (stack[sp] == 0) throw new DivideByZeroException();
                        stack[sp - 1] /= stack[sp];
                        break;
                    case OpCode.Neg: stack[sp - 1] = -stack[sp - 1]; break;
                    case OpCode.Sin: stack[sp - 1] = Math.Sin(stack[sp - 1]); break;
                    case OpCode.Cos: stack[sp - 1] = Math.Cos(stack[sp - 1]); break;
                    case OpCode.Sqrt: stack[sp - 1] = Math.Sqrt(stack[sp - 1]); break;
                    case OpCode.Pow:
                        sp--;
                        stack[sp - 1] = Math.Pow(stack[sp - 1], stack[sp]);
                        break;
                }
            }

            return stack[0];
        }
    }

    public class BytecodeFormulaCompiler
    {
        private string _expression;
        private int _pos;
        private List<Instruction> _instructions;
        private Dictionary<string, int> _varMap;
        private List<string> _varList;

        // 1. Автоматическое определение переменных: теперь их не нужно передавать вручную
        public CompiledFormula Compile(string expression)
        {
            _expression = expression.Replace(" ", "").ToLower();
            _pos = 0;
            _instructions = new List<Instruction>();
            _varMap = new Dictionary<string, int>();
            _varList = new List<string>();

            ParseAddSubtract();

            if (_pos < _expression.Length)
                throw new Exception($"Неожиданный символ '{_expression[_pos]}' на позиции {_pos}");

            Instruction[] optimized = OptimizeConstantFolding(_instructions);

            // Вычисляем пиковую глубину стека для оптимизированного байт-кода
            int maxStackDepth = CalculateMaxStackDepth(optimized);

            return new CompiledFormula(optimized, _varList, maxStackDepth);
        }

        // Статический анализ байт-кода: симулируем изменение указателя стека (sp)
        private static int CalculateMaxStackDepth(Instruction[] bytecode)
        {
            int currentDepth = 0;
            int maxDepth = 0;

            foreach (ref readonly var instr in bytecode.AsSpan())
            {
                switch (instr.Code)
                {
                    // Кладут 1 значение на стек (+1)
                    case OpCode.PushConst:
                    case OpCode.PushVar:
                        currentDepth++;
                        if (currentDepth > maxDepth)
                            maxDepth = currentDepth;
                        break;

                    // Забирают 2 значения, кладут 1 (-1)
                    case OpCode.Add:
                    case OpCode.Sub:
                    case OpCode.Mul:
                    case OpCode.Div:
                    case OpCode.Pow:
                        currentDepth--;
                        break;

                    // Забирают 1 значение, кладут 1 (глубина не меняется)
                    case OpCode.Neg:
                    case OpCode.Sin:
                    case OpCode.Cos:
                    case OpCode.Sqrt:
                        break;
                }
            }

            return Math.Max(1, maxDepth);
        }

        private void ParseAddSubtract()
        {
            ParseMultiplyDivide();

            while (_pos < _expression.Length && (_expression[_pos] == '+' || _expression[_pos] == '-'))
            {
                char op = _expression[_pos++];
                ParseMultiplyDivide();
                _instructions.Add(new Instruction(op == '+' ? OpCode.Add : OpCode.Sub));
            }
        }

        private void ParseMultiplyDivide()
        {
            ParsePrimary();

            while (_pos < _expression.Length && (_expression[_pos] == '*' || _expression[_pos] == '/'))
            {
                char op = _expression[_pos++];
                ParsePrimary();
                _instructions.Add(new Instruction(op == '*' ? OpCode.Mul : OpCode.Div));
            }
        }

        private void ParsePrimary()
        {
            if (_pos >= _expression.Length)
                throw new Exception("Неожиданный конец формулы");

            if (_expression[_pos] == '(')
            {
                _pos++;
                ParseAddSubtract();
                if (_pos >= _expression.Length || _expression[_pos] != ')')
                    throw new Exception("Ожидалась закрывающая скобка ')'");
                _pos++;
                return;
            }

            if (_expression[_pos] == '-')
            {
                _pos++;
                ParsePrimary();
                _instructions.Add(new Instruction(OpCode.Neg));
                return;
            }

            // 3. Обработка функций и автоматическая регистрация переменных
            if (char.IsLetter(_expression[_pos]))
            {
                int start = _pos;
                while (_pos < _expression.Length && char.IsLetter(_expression[_pos]))
                    _pos++;

                string identifier = _expression.Substring(start, _pos - start);

                // Если после имени идет '(' — это математическая функция
                if (_pos < _expression.Length && _expression[_pos] == '(')
                {
                    ParseFunction(identifier);
                    return;
                }

                // Иначе это переменная: регистрируем её, если встретили впервые
                if (!_varMap.TryGetValue(identifier, out int index))
                {
                    index = _varList.Count;
                    _varMap[identifier] = index;
                    _varList.Add(identifier);
                }

                _instructions.Add(new Instruction(OpCode.PushVar, varIndex: index));
                return;
            }

            int numStart = _pos;
            while (_pos < _expression.Length && (char.IsDigit(_expression[_pos]) || _expression[_pos] == '.'))
                _pos++;

            if (numStart == _pos)
                throw new Exception($"Ожидалось число, переменная или '(', но найдено '{_expression[_pos]}'");

            string numberStr = _expression.Substring(numStart, _pos - numStart);
            double value = double.Parse(numberStr, CultureInfo.InvariantCulture);
            _instructions.Add(new Instruction(OpCode.PushConst, value: value));
        }

        private void ParseFunction(string funcName)
        {
            _pos++; // Пропускаем '('

            if (funcName == "pow")
            {
                // Для pow(a, b) парсим два аргумента через запятую
                ParseAddSubtract();
                if (_pos >= _expression.Length || _expression[_pos] != ',')
                    throw new Exception("Функция pow ожидает два аргумента через запятую: pow(основание, степень)");
                _pos++; // Пропускаем ','
                ParseAddSubtract();

                if (_pos >= _expression.Length || _expression[_pos] != ')')
                    throw new Exception("Ожидалась закрывающая скобка ')' после pow");
                _pos++;

                _instructions.Add(new Instruction(OpCode.Pow));
                return;
            }

            // Остальные функции принимают один аргумент
            ParseAddSubtract();
            if (_pos >= _expression.Length || _expression[_pos] != ')')
                throw new Exception($"Ожидалась закрывающая скобка ')' после {funcName}");
            _pos++;

            OpCode opCode = funcName switch
            {
                "sin" => OpCode.Sin,
                "cos" => OpCode.Cos,
                "sqrt" => OpCode.Sqrt,
                _ => throw new Exception($"Неизвестная функция '{funcName}'")
            };

            _instructions.Add(new Instruction(opCode));
        }

        // Оптимизатор: прогоняет байт-код через виртуальный стек и заранее вычисляет константные ветки
        private Instruction[] OptimizeConstantFolding(List<Instruction> raw)
        {
            var stack = new Stack<Instruction>();

            foreach (var instr in raw)
            {
                if (instr.Code == OpCode.PushConst || instr.Code == OpCode.PushVar)
                {
                    stack.Push(instr);
                    continue;
                }

                // Унарные операции (Neg, Sin, Cos, Sqrt)
                if (instr.Code is OpCode.Neg or OpCode.Sin or OpCode.Cos or OpCode.Sqrt)
                {
                    var arg = stack.Peek();
                    if (arg.Code == OpCode.PushConst)
                    {
                        stack.Pop();
                        double res = instr.Code switch
                        {
                            OpCode.Neg => -arg.Value,
                            OpCode.Sin => Math.Sin(arg.Value),
                            OpCode.Cos => Math.Cos(arg.Value),
                            OpCode.Sqrt => Math.Sqrt(arg.Value),
                            _ => 0
                        };
                        stack.Push(new Instruction(OpCode.PushConst, value: res));
                    }
                    else
                    {
                        stack.Push(instr);
                    }
                    continue;
                }

                // Бинарные операции (Add, Sub, Mul, Div, Pow)
                if (stack.Count >= 2)
                {
                    var right = stack.Pop();
                    var left = stack.Peek();

                    // Если оба операнда — константы, вычисляем их прямо сейчас!
                    if (left.Code == OpCode.PushConst && right.Code == OpCode.PushConst)
                    {
                        stack.Pop();
                        double res = instr.Code switch
                        {
                            OpCode.Add => left.Value + right.Value,
                            OpCode.Sub => left.Value - right.Value,
                            OpCode.Mul => left.Value * right.Value,
                            OpCode.Div => right.Value != 0 ? left.Value / right.Value : throw new DivideByZeroException(),
                            OpCode.Pow => Math.Pow(left.Value, right.Value),
                            _ => 0
                        };

                        stack.Push(new Instruction(OpCode.PushConst, value: res));
                        continue;
                    }
                    else
                    {
                        stack.Push(right); // Возвращаем правый операнд на место
                    }
                }
                stack.Push(instr);
            }
            // Разворачиваем стек обратно в линейный список инструкций
            var optimized = stack.ToArray();
            Array.Reverse(optimized);
            return optimized;
        }
    }
}