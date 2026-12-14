
    using Microsoft.Win32;
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Globalization;
    using System.IO;
    using System.Text.Json;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Media;

    namespace WpfFormulaParser
    {
        // Модель для удобной сериализации всей таблицы в JSON
        public class TableDocument
        {
            public List<string> Columns { get; set; } = new();
            public List<Dictionary<string, object>> Rows { get; set; } = new();
        }

        public partial class MainWindow : Window
        {
            private DataTable _table;
            private BytecodeFormulaCompiler _compiler;
            private Dictionary<string, CompiledFormula> _formulaCache = new();
            private bool _isInitializing = true;

            public MainWindow()
            {
                InitializeComponent();
                _compiler = new BytecodeFormulaCompiler();
                InitTable();
                _isInitializing = false;

                // Первый расчет сразу при запуске
                Recalculate(silent: true);
            }

            private void InitTable()
            {
                _table = new DataTable();
                _table.Columns.Add("Formula", typeof(string));

                for (int i = 0; i < 4; i++)
                    AddNextLetterColumn();

                _table.Rows.Add("A * x + B", 2, 5, 0, 0);
                _table.Rows.Add("A * x * x + B * x + C", 3, -4, 10, 0);
                _table.Rows.Add("sin(A * x) + D", 1.5, 0, 0, 100);

                AttachTableEvents();
            }

            private void AttachTableEvents()
            {
                // Подписываемся на изменение ячеек и удаление строк для автопересчета
                _table.RowChanged += (s, e) => Recalculate(silent: true);
                _table.RowDeleted += (s, e) => Recalculate(silent: true);
                FormulaGrid.ItemsSource = _table.DefaultView;
            }

            private void AddNextLetterColumn()
            {
                int letterIndex = _table.Columns.Count - 1;
                if (letterIndex >= 26)
                {
                    MessageBox.Show("Достигнут предел алфавита (Z).");
                    return;
                }

                string colName = ((char)('A' + letterIndex)).ToString();
                _table.Columns.Add(colName, typeof(double));
            }

            private void AddColumn_Click(object sender, RoutedEventArgs e)
            {
                AddNextLetterColumn();
                FormulaGrid.ItemsSource = null;
                FormulaGrid.ItemsSource = _table.DefaultView;
            }

            private void FormulaGrid_LoadingRow(object sender, DataGridRowEventArgs e)
            {
                e.Row.Header = e.Row.GetIndex().ToString();
            }

            // Автопересчет при вводе текста в поля Индекс строки или X
            private void Input_TextChanged(object sender, TextChangedEventArgs e)
            {
                if (!_isInitializing)
                    Recalculate(silent: true);
            }

            // Ручной пересчет по кнопке (с показом всплывающих окон при ошибках)
            private void Calc_Click(object sender, RoutedEventArgs e)
            {
                Recalculate(silent: false);
            }

            // Универсальный метод расчета (silent = true не спамит MessageBox при вводе)
            private void Recalculate(bool silent)
            {
                if (_table == null || ResultText == null) return;

                try
                {
                    if (!int.TryParse(RowIndexBox.Text, out int rowIndex) || rowIndex < 0 || rowIndex >= _table.Rows.Count)
                        throw new Exception("Некорректный индекс строки");

                    string xText = XValueBox.Text.Replace(',', '.');
                    if (!double.TryParse(xText, NumberStyles.Any, CultureInfo.InvariantCulture, out double xVal))
                        throw new Exception("Некорректное значение X");

                    DataRow row = _table.Rows[rowIndex];
                    if (row.RowState == DataRowState.Deleted || row.RowState == DataRowState.Detached)
                        return;

                    string formulaText = row["Formula"]?.ToString();
                    if (string.IsNullOrWhiteSpace(formulaText))
                        throw new Exception("В строке не задана формула");

                    if (!_formulaCache.TryGetValue(formulaText, out CompiledFormula compiled))
                    {
                        compiled = _compiler.Compile(formulaText);
                        _formulaCache[formulaText] = compiled;
                    }

                    double[] args = new double[compiled.Variables.Count];

                    for (int i = 0; i < compiled.Variables.Count; i++)
                    {
                        string varName = compiled.Variables[i];

                        if (varName == "x")
                        {
                            args[i] = xVal;
                        }
                        else
                        {
                            string colName = varName.ToUpper();
                            if (!_table.Columns.Contains(colName))
                                throw new Exception($"Отсутствует столбец '{colName}'");

                            object cellValue = row[colName];
                            args[i] = cellValue == DBNull.Value ? 0.0 : Convert.ToDouble(cellValue);
                        }
                    }

                    double result = compiled.Evaluate(args);
                    ResultText.Foreground = new SolidColorBrush(Color.FromRgb(0, 90, 158));
                    ResultText.Text = $"Результат: {result:G10}";
                }
                catch (Exception ex)
                {
                    // При автопересчете просто пишем текст ошибки красным, чтобы не мешать вводу
                    ResultText.Foreground = Brushes.Crimson;
                    ResultText.Text = $"Ошибка: {ex.Message}";

                    if (!silent)
                        MessageBox.Show(ex.Message, "Ошибка вычисления", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }

            // --- СОХРАНЕНИЕ И ЗАГРУЗКА JSON ---

            private void SaveJson_Click(object sender, RoutedEventArgs e)
            {
                // Завершаем редактирование текущей ячейки, чтобы данные попали в DataTable
                FormulaGrid.CommitEdit(DataGridEditingUnit.Row, true);

                var dialog = new SaveFileDialog
                {
                    Filter = "JSON файлы (*.json)|*.json",
                    DefaultExt = "json",
                    FileName = "formulas.json"
                };

                if (dialog.ShowDialog() != true) return;

                try
                {
                    var doc = new TableDocument();
                    foreach (DataColumn col in _table.Columns)
                        doc.Columns.Add(col.ColumnName);

                    foreach (DataRow row in _table.Rows)
                    {
                        if (row.RowState == DataRowState.Deleted) continue;

                        var rowDict = new Dictionary<string, object>();
                        foreach (DataColumn col in _table.Columns)
                        {
                            rowDict[col.ColumnName] = row[col] == DBNull.Value ? null : row[col];
                        }
                        doc.Rows.Add(rowDict);
                    }

                    var options = new JsonSerializerOptions { WriteIndented = true };
                    string json = JsonSerializer.Serialize(doc, options);
                    File.WriteAllText(dialog.FileName, json);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Ошибка сохранения: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }

            private void LoadJson_Click(object sender, RoutedEventArgs e)
            {
                var dialog = new OpenFileDialog
                {
                    Filter = "JSON файлы (*.json)|*.json"
                };

                if (dialog.ShowDialog() != true) return;

                try
                {
                    string json = File.ReadAllText(dialog.FileName);
                    var doc = JsonSerializer.Deserialize<TableDocument>(json);
                    if (doc == null || doc.Columns.Count == 0) return;

                    var newTable = new DataTable();
                    foreach (string colName in doc.Columns)
                    {
                        Type colType = colName == "Formula" ? typeof(string) : typeof(double);
                        newTable.Columns.Add(colName, colType);
                    }

                    foreach (var rowDict in doc.Rows)
                    {
                        DataRow newRow = newTable.NewRow();
                        foreach (string colName in doc.Columns)
                        {
                            if (!rowDict.TryGetValue(colName, out object val) || val == null)
                            {
                                newRow[colName] = DBNull.Value;
                                continue;
                            }

                            // System.Text.Json при десериализации в object возвращает JsonElement
                            if (val is JsonElement elem)
                            {
                                if (colName == "Formula")
                                    newRow[colName] = elem.GetString();
                                else if (elem.ValueKind == JsonValueKind.Number)
                                    newRow[colName] = elem.GetDouble();
                                else
                                    newRow[colName] = DBNull.Value;
                            }
                        }
                        newTable.Rows.Add(newRow);
                    }

                    _table = newTable;
                    FormulaGrid.ItemsSource = null;
                    AttachTableEvents();
                    Recalculate(silent: true);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Ошибка загрузки: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
    }
