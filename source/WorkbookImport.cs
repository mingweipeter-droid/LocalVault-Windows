using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using ExcelDataReader;
using ExcelDataReader.Exceptions;
using ExcelNumberFormat;

internal static class WorkbookImport
{
    // Resolve only the two bundled libraries. No installation or extraction is needed.
    internal static Assembly ResolveLibrary(object sender, ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name;
        if (name != "ExcelDataReader" && name != "ExcelNumberFormat") return null;
        using (var stream = typeof(WorkbookImport).Assembly.GetManifestResourceStream(name + ".dll"))
        {
            if (stream == null) return null;
            using (var reader = new BinaryReader(stream))
                return Assembly.Load(reader.ReadBytes((int)stream.Length));
        }
    }

    sealed class Row
    {
        internal int Number;
        internal string[] Cells;
        internal bool LongNumber;
    }

    internal static List<SmartRecord> Read(Stream stream)
    {
        try
        {
            if (stream.Length < 8) throw new InvalidDataException();
            bool compressed = stream.ReadByte() == 'P' && stream.ReadByte() == 'K';
            stream.Position = 0;
            if (compressed)
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, true))
                {
                    if (archive.Entries.Count > 4096 || archive.Entries.Sum(x => x.Length) > 64L * 1024 * 1024)
                        throw new InputProblem("工作簿展开后过大，请只保留要导入的工作表再试。");
                }
                stream.Position = 0;
            }
            var options = new ExcelReaderConfiguration {
                SinglePassMode = true, LeaveOpen = true, FallbackEncoding = Encoding.GetEncoding(936)
            };
            var result = new List<SmartRecord>();
            int sheet = 0, textBudget = 1000000, cellBudget = 2000000;
            using (var reader = ExcelReaderFactory.CreateReader(stream, options))
            {
                do
                {
                    sheet++;
                    var rows = ReadRows(reader, ref textBudget, ref cellBudget);
                    ParseSheet(rows, sheet, result);
                }
                while (reader.NextResult());
            }
            if (result.Count == 0) throw new InputProblem("工作簿里没有可导入的资料，请检查表头下方是否有数据。");
            return result;
        }
        catch (InputProblem) { throw; }
        catch (InvalidPasswordException)
        {
            throw new InputProblem("工作簿设有打开密码。请在 WPS 或 Excel 中打开，复制需要的单元格后按 Ctrl + V 收纳。");
        }
        catch (Exception)
        {
            throw new InputProblem("无法读取工作簿。请确认文件能正常打开，并且是 XLS 或 XLSX 格式。");
        }
    }

    static List<Row> ReadRows(IExcelDataReader reader, ref int textBudget, ref int cellBudget)
    {
        var rows = new List<Row>();
        int number = 0;
        while (reader.Read())
        {
            number++;
            cellBudget -= Math.Max(1, reader.FieldCount);
            if (cellBudget < 0) throw new InputProblem("工作表范围过大，请复制有数据的区域分批导入。");
            var cells = new List<string>();
            bool longNumber = false;
            for (int col = 0; col < reader.FieldCount; col++)
            {
                if (reader.GetCellError(col) != null)
                    throw new InputProblem("工作表包含错误值，请先在 WPS 或 Excel 中检查公式。");
                object value = reader.GetValue(col);
                if (value == null || value is DBNull) continue;
                string text = DisplayValue(reader, col, value);
                if (text.Length == 0) continue;
                if (col > 255) throw new InputProblem("请将需要导入的数据移到工作表的前 256 列。");
                textBudget -= text.Length;
                if (textBudget < 0) throw new InputProblem("工作簿文字过多，请分批导入。");
                if (text.IndexOf('\0') >= 0) throw new InputProblem("工作簿包含无法显示的空字符，请检查单元格内容。");
                if (value is double && Math.Abs((double)value) >= 1e15) longNumber = true;
                while (cells.Count < col) cells.Add("");
                cells.Add(text);
            }
            if (cells.Count == 0) continue;
            if (rows.Count >= 3000) throw new InputProblem("工作表行数过多，请分批导入。");
            rows.Add(new Row { Number = number, Cells = cells.ToArray(), LongNumber = longNumber });
        }
        return rows;
    }

    static string DisplayValue(IExcelDataReader reader, int column, object value)
    {
        if (value is string) return (string)value;
        var culture = CultureInfo.InvariantCulture;
        string format = reader.GetNumberFormatString(column);
        if (!String.IsNullOrEmpty(format) && !format.Equals("General", StringComparison.OrdinalIgnoreCase) && format != "@")
        {
            var code = new NumberFormat(format);
            if (code.IsValid)
            {
                string formatted = code.Format(value, culture, false);
                if (!String.IsNullOrEmpty(formatted)) return formatted;
            }
        }
        if (value is double)
        {
            double number = (double)value;
            return number.ToString(number == Math.Truncate(number) ? "0" : "R", culture);
        }
        if (value is DateTime) return ((DateTime)value).ToString("yyyy-MM-dd HH:mm:ss", culture);
        return Convert.ToString(value, culture);
    }

    static void ParseSheet(List<Row> rows, int sheet, List<SmartRecord> result)
    {
        if (rows.Count == 0) return;
        string[] columns = rows[0].Cells.Select(SmartTable.Header).ToArray();
        int known = columns.Count(c => c != null);
        bool header = known >= 2 || (known == 1 && columns.Length == 1 && rows.All(r => r.Cells.Length == 1));
        string heading = header ? String.Join("\t", rows[0].Cells) + Environment.NewLine : "";
        if ((long)heading.Length * rows.Count > 1000000)
            throw new InputProblem("表头文字过多，请缩短表头再导入。");

        for (int i = header ? 1 : 0; i < rows.Count; i++)
        {
            Row row = rows[i];
            var cells = row.Cells;
            var source = heading + String.Join("\t", cells);
            var parsed = new List<SmartRecord>();
            if (header)
            {
                // Excel usually omits trailing blank cells.
                if (cells.Length < columns.Length)
                    cells = cells.Concat(Enumerable.Repeat("", columns.Length - cells.Length)).ToArray();
                parsed.Add(SmartTable.Classify(columns, cells, source));
            }
            else if (cells.Length == 1)
            {
                // Keep consecutive lines together for vertical email/password pairs.
                var lines = new StringBuilder(cells[0]);
                while (i + 1 < rows.Count && rows[i + 1].Cells.Length == 1 &&
                       rows[i + 1].Number == rows[i].Number + 1)
                    lines.AppendLine().Append(rows[++i].Cells[0]);
                parsed.AddRange(SmartParser.Parse(lines.ToString()));
            }
            else
            {
                parsed.Add(ReadUnlabelledRow(cells, source));
            }
            if (result.Count + parsed.Count > Intake.MaxRows)
                throw new InputProblem("一次最多收纳 300 条，请分批导入。");
            foreach (var record in parsed)
            {
                if (row.LongNumber)
                {
                    record.NeedsReview = true;
                    record.Reason = "长号码以数值保存，可能存在舍入，请与原始号码核对。";
                }
                string position = "第 " + sheet + " 张表";
                if (row == rows[i]) position += " · 第 " + row.Number + " 行";
                record.Reason = position + "　" + record.Reason;
                result.Add(record);
            }
        }
    }

    static SmartRecord ReadUnlabelledRow(string[] cells, string source)
    {
        string[] guess = null;
        if (cells.Length <= 3 && SmartParser.IsMailAddress(cells[0]))
            guess = new[] { "电子邮箱", "密码", "备注" };
        else if (cells.Length <= 4 && (cells[0].StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                                      cells[0].StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            guess = new[] { "管理地址", "账号", "密码", "备注" };
        if (guess != null)
        {
            var record = SmartTable.Classify(guess.Take(cells.Length).ToArray(), cells, source);
            record.NeedsReview = true;
            record.Reason = "按列顺序识别，请确认字段。";
            return record;
        }
        if (cells.Any(s => s.Contains("\t") || s.Contains("\n") || s.Contains("\r")))
            return SmartTable.Review(source);
        var records = SmartParser.Parse(source);
        return records.Count == 1 ? records[0] : SmartTable.Review(source);
    }
}
