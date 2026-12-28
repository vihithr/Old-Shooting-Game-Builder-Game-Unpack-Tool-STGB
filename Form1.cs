using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace STGBUNPACK_SHARP
{
    public partial class Form1 : Form
    {
        string sbdData;
        Encoding eucJp = Encoding.GetEncoding("shift_jis");
        public Form1()
        {
            InitializeComponent();
        }

        private void button1_Click(object sender, EventArgs e)
        {
            Thread thread1;
            thread1 = new Thread(new ParameterizedThreadStart(unpack));
            thread1.Start(textBox1.Text);
        }

        public void unpack(object objpath)
        {
            string file_path = (string)objpath;
            SetText("未完成");
            ControlProgressZero(0);
            int currentIndex = -1;
            int currentPtr = -1;
            int currentFileLength = -1;
            int currentFileAddr = -1;
            string currentRawName = string.Empty;
            string currentResolvedName = string.Empty;
            int data_Count = -1;
            int sbd_file_data_ptr = 0;
            int crcMatchedCount = 0;
            int fallbackMatchedCount = 0;
            int duplicateCount = 0;
            bool parsedStrictTree = false;

            try
            {
                using (FileStream file = new FileStream(file_path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    byte[] header16 = ReadExactBytes(file, 0, 0x10);
                    if (!SbArchiveResolver.IsMlovMagic(header16))
                    {
                        Console.WriteLine("warning: archive header magic is not MLOV, continuing with legacy layout.");
                    }

                    data_Count = BitConverter.ToInt32(header16, 8);
                    Console.WriteLine(data_Count);
                    SetControlProgressMax(data_Count);

                    int indexBlockSize = data_Count * 0x40;
                    if (data_Count < 0 || 0x10L + indexBlockSize > file.Length)
                    {
                        throw new Exception("索引块超出文件长度");
                    }

                    byte[] indexBlock = ReadExactBytes(file, 0x10, indexBlockSize);
                    List<MlovEntry> entries = ParseIndexEntries(indexBlock, data_Count);

                    byte[] sbdBytes = entries.Count > 0
                        ? ReadExactBytes(file, entries[0].Offset, entries[0].Length)
                        : new byte[0];
                    sbdData = eucJp.GetString(sbdBytes);

                    // 优先使用逆向还原的 SB 逆序 CRC32 哈希进行 100% 精确路径匹配。
                    Dictionary<int, string> exactNames = SbArchiveResolver.ResolveEntryNames(
                        entries,
                        sbdBytes,
                        out parsedStrictTree);
                    Console.WriteLine("CRC32 resolved: " + exactNames.Count + "/" + data_Count + " (strictSbd=" + parsedStrictTree + ")");

                    Dictionary<string, int> seenOutputPaths = new Dictionary<string, int>(StringComparer.Ordinal);
                    string outputRoot = Path.Combine(Path.GetDirectoryName(file_path), "UnpackData");

                    for (int i = 0; i < entries.Count; i++)
                    {
                        MlovEntry entry = entries[i];
                        currentIndex = entry.Index;
                        currentPtr = 0x10 + (entry.Index * 0x40);
                        currentFileLength = entry.Length;
                        currentFileAddr = entry.Offset;
                        currentRawName = entry.ShortName;

                        string file_Name;
                        if (exactNames.TryGetValue(entry.Index, out file_Name))
                        {
                            crcMatchedCount++;
                        }
                        else
                        {
                            // 若归档缺少精确字符串匹配，则回退至原有正则扫描逻辑。
                            file_Name = search_in_sbdfile(entry.ShortName, ref sbd_file_data_ptr);
                            fallbackMatchedCount++;
                        }

                        bool isDuplicate;
                        string safeRelPath = SbArchiveResolver.BuildUniqueRelativePath(
                            file_Name,
                            seenOutputPaths,
                            out isDuplicate);
                        if (isDuplicate)
                        {
                            duplicateCount++;
                        }
                        currentResolvedName = safeRelPath;

                        byte[] file_Data = ReadExactBytes(file, entry.Offset, entry.Length);
                        save_file(outputRoot, safeRelPath, file_Data);
                        ControlProgressAdd(0);
                    }
                }

                SetText(string.Format(
                    "完成 (CRC精确: {0}/{1}, 回退: {2}, 重复: {3})",
                    crcMatchedCount,
                    data_Count,
                    fallbackMatchedCount,
                    duplicateCount));
            }
            catch (Exception ex)
            {
                string summary = BuildUnpackErrorSummary(
                    ex,
                    file_path,
                    data_Count,
                    currentIndex,
                    currentPtr,
                    currentFileLength,
                    currentFileAddr,
                    currentRawName,
                    currentResolvedName,
                    sbd_file_data_ptr
                );

                WriteDiagnosticLog(file_path, summary);
                Console.WriteLine(summary);
                SetText("解包失败，详见日志");
            }
        }

        private void button2_Click(object sender, EventArgs e)
        {
            OpenFileDialog dialog = new OpenFileDialog();
            if (dialog.ShowDialog(this) == System.Windows.Forms.DialogResult.OK)
            {
                textBox1.Text = dialog.FileName;
            }
        }
        private byte[] ReadExactBytes(FileStream file, long offset, int length)
        {
            if (offset < 0 || length < 0 || offset + length > file.Length)
            {
                throw new Exception(string.Format("读取范围超出文件长度: offset=0x{0:X}, length=0x{1:X}, fileLen=0x{2:X}", offset, length, file.Length));
            }

            byte[] buffer = new byte[length];
            file.Seek(offset, SeekOrigin.Begin);
            int readTotal = 0;
            while (readTotal < length)
            {
                int n = file.Read(buffer, readTotal, length - readTotal);
                if (n <= 0)
                {
                    throw new EndOfStreamException(string.Format("读取提前结束: offset=0x{0:X}, read={1}/{2}", offset, readTotal, length));
                }
                readTotal += n;
            }
            return buffer;
        }

        private List<MlovEntry> ParseIndexEntries(byte[] indexBlock, int dataCount)
        {
            List<MlovEntry> entries = new List<MlovEntry>(dataCount);
            for (int i = 0; i < dataCount; i++)
            {
                int ptr = i * 0x40;
                entries.Add(new MlovEntry
                {
                    Index = i,
                    NameHash = BitConverter.ToUInt32(indexBlock, ptr),
                    Length = BitConverter.ToInt32(indexBlock, ptr + 4),
                    Offset = BitConverter.ToInt32(indexBlock, ptr + 12),
                    Flag = BitConverter.ToUInt32(indexBlock, ptr + 16),
                    ShortName = eucJp.GetString(indexBlock, ptr + 0x30, 0x10).TrimEnd('\0')
                });
            }
            return entries;
        }

        private void save_file(string outputRoot, string file_path, byte[] file_Data)
        {
            if (file_path.EndsWith("\\") || file_path.EndsWith("/"))
            {
                file_path = file_path.Substring(0, file_path.Length - 1);
            }
            file_path = file_path.Replace("\0", "");
            SetText(file_path);
            string fullPath = Path.Combine(outputRoot, file_path);
            string directory = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }
            try
            {
                File.WriteAllBytes(fullPath, file_Data);
            }
            catch
            {
                string fallbackDir = Path.Combine(outputRoot, "_ErrorData");
                Directory.CreateDirectory(fallbackDir);
                File.WriteAllBytes(Path.Combine(fallbackDir, Guid.NewGuid().ToString("N") + ".dat"), file_Data);
            }
        }

        private string search_in_sbdfile(string head_data,ref int sbd_file_ptr)
        {
            if (head_data == null)
            {
                return string.Empty;
            }

            string oriname = head_data;
            string file_full_name="";
            int index = head_data.IndexOf('.');
            bool pointDelete = false;
            if (index >= 0)
            {
                head_data = head_data.Substring(0, index);
                //Console.WriteLine(head_data); // 输出 "Hello"
            }
            head_data = head_data.Replace("\\", "\\\\");
            head_data = head_data.Replace("^", "\\^");
            head_data = head_data.Replace("@", "\\@");
            head_data = head_data.Replace("$", "\\$");
            head_data = head_data.Replace("(", "\\(");
            head_data = head_data.Replace(")", "\\)");
            head_data = head_data.Replace("*", "\\*");
            head_data = head_data.Replace("+", "\\+");
            head_data = head_data.Replace(".", "\\.");
            head_data = head_data.Replace("[", "\\[");
            head_data = head_data.Replace("]", "\\]");
            head_data = head_data.Replace("{", "\\{");
            head_data = head_data.Replace("}", "\\}");
            head_data = head_data.Replace("?", "");

            // Guard against empty/whitespace placeholders in header names.
            if (string.IsNullOrWhiteSpace(head_data))
            {
                Console.WriteLine("empty head_data from index name: " + oriname.Replace("\0", "\\0"));
                return oriname;
            }

            int point = head_data.IndexOf("・");
            if (head_data.EndsWith("・") && point > 0)
            {
                pointDelete = true;
                head_data = head_data.Remove(point, 1);
            }
            string pattern = (head_data+ @"+(.*?\.(bmp|png|mp3|ogg|wav|jpg|midi|sbd|gif|raw|aac|wma))");

            // 只改调用方式：从 sbd_file_ptr 之后继续匹配，不再每个文件都把整个
            // 字符串表枚举一遍（原写法里 matches.Count 会强制全量枚举）。
            // 匹配条件、扩展名集合、非法字符过滤、'・' 处理都与原来一致；
            // 未命中时回退到原来的 Matches 枚举，因此除了"原枚举被跨 NUL 的贪婪
            // 匹配吞掉候选"这种漏扫外，命名结果与原来完全相同。
            int scan = sbd_file_ptr + 1;
            if (scan < 0)
            {
                scan = 0;
            }
            if (scan < sbdData.Length)
            {
                Regex cursorRegex = new Regex(pattern, RegexOptions.IgnoreCase);
                Match cursorMatch = cursorRegex.Match(sbdData, scan);
                while (cursorMatch.Success)
                {
                    if (cursorMatch.Value.IndexOfAny(Path.GetInvalidPathChars()) < 0)
                    {
                        sbd_file_ptr = cursorMatch.Index;
                        string cursorName = cursorMatch.Value;
                        if (pointDelete)
                            if (point > 0)
                                cursorName = cursorName.Insert(point, "・");
                        return cursorName;
                    }
                    // 推进方式必须与 MatchCollection 枚举器一致（上一个匹配的末尾），
                    // 用 Index+1 会额外找到"起点落在上一个匹配内部"的匹配。
                    scan = cursorMatch.Index + cursorMatch.Length;
                    cursorMatch = (scan < sbdData.Length) ? cursorRegex.Match(sbdData, scan) : Match.Empty;
                }
            }

            MatchCollection matches = Regex.Matches(sbdData, pattern, RegexOptions.IgnoreCase);
            if (matches.Count == 0)
            {
                Console.WriteLine("nomatch"+ oriname + pattern);
                return oriname;
            }

            foreach (Match match in matches)
            {

                if (match.Value.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                    continue;
                if (match.Index > sbd_file_ptr)
                {
                    file_full_name = match.Value;
                    sbd_file_ptr = match.Index;
                    break;
                }
                try
                {
                    if (match == matches[matches.Count - 1])
                        return oriname;
                }
                catch
                {
                    return oriname;
                }
            }

            if (file_full_name.Length == 0)
            {
                // 修复漏扫造成的丢文件：原实现在"枚举到的匹配全部含非法路径字符"时
                // 返回空串（其它三个失败分支都是回退头名）。空串会被 save_file 拼成
                // UnpackData 目录本身、写盘失败后被 catch 转写成 UnpackData\ErrorData.dat，
                // 多个条目互相覆盖 —— 内容静默丢失。这里统一回退到头名。
                Console.WriteLine("nomatch"+ oriname + pattern);
                return oriname;
            }
            if (pointDelete)
                if (point > 0)
                    file_full_name = file_full_name.Insert(point, "・");
            return file_full_name;
        }

        private string BuildUnpackErrorSummary(
            Exception ex,
            string archivePath,
            int dataCount,
            int currentIndex,
            int currentPtr,
            int currentFileLength,
            int currentFileAddr,
            string currentRawName,
            string currentResolvedName,
            int sbdPtr)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== STGB Unpack Diagnostic ===");
            sb.AppendLine("Time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
            sb.AppendLine("Archive: " + archivePath);
            sb.AppendLine("ErrorType: " + ex.GetType().FullName);
            sb.AppendLine("ErrorMessage: " + ex.Message);
            sb.AppendLine("Summary: 解包过程中发生异常，已记录当前索引与文件上下文。");
            sb.AppendLine("--- Context ---");
            sb.AppendLine("data_Count: " + dataCount);
            sb.AppendLine("current_index: " + currentIndex);
            sb.AppendLine("index_ptr: " + currentPtr);
            sb.AppendLine("file_length: " + currentFileLength);
            sb.AppendLine("file_addr: " + currentFileAddr);
            sb.AppendLine("raw_name: " + (currentRawName ?? string.Empty).Replace("\0", "\\0"));
            sb.AppendLine("resolved_name: " + (currentResolvedName ?? string.Empty).Replace("\0", "\\0"));
            sb.AppendLine("sbd_file_ptr: " + sbdPtr);
            sb.AppendLine("--- Exception ---");
            sb.AppendLine(ex.ToString());
            sb.AppendLine();
            return sb.ToString();
        }

        private void WriteDiagnosticLog(string archivePath, string message)
        {
            try
            {
                string baseDir = Path.GetDirectoryName(archivePath);
                if (string.IsNullOrEmpty(baseDir))
                {
                    baseDir = AppDomain.CurrentDomain.BaseDirectory;
                }

                string outDir = Path.Combine(baseDir, "UnpackData");
                Directory.CreateDirectory(outDir);
                string logPath = Path.Combine(outDir, "unpack_diagnose.log");
                File.AppendAllText(logPath, message, Encoding.UTF8);
            }
            catch (Exception ioEx)
            {
                Console.WriteLine("write diagnostic log failed: " + ioEx.Message);
            }
        }

        public void SetControlProgressMax(int value)
        {
            new Thread(() =>
            {
                Action<int> action = (data) =>
                {
                    progressBar1.Maximum = data;
                };
                Invoke(action, value);
            }).Start();
        }

        public void ControlProgressAdd(int dat)
        {
            new Thread(() =>
            {
                Action<int> action = (data) =>
                {
                    progressBar1.Value++;
                };
                Invoke(action,dat);
            }).Start();
        }

        public void ControlProgressZero(int dat)
        {
            new Thread(() =>
            {
                Action<int> action = (data) =>
                {
                    progressBar1.Value=0;
                };
                Invoke(action,dat);
            }).Start();
        }

        public void SetText(string str)
        {

            new Thread(() =>
            {
                Action<string> action = (data) =>
                {
                    label1.Text=data;
                };
                Invoke(action, str);
            }).Start();

        }
    }
}
