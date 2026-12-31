using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

class Record {
    public string Time;
    public double TOJ;
    public int RPM;
    public int Speed;
    public double Volt;
    public double UOZ;
    public double TPS;
    public double MAF;
    public double MafAdc;
    public double InjMs;
    public double KKor;
    public double O2_1;
    public double O2_2;
    public int IAC;
}

class Program {
    [STAThread]
    static void Main() {
        Application.EnableVisualStyles();
        OpenFileDialog dlg = new OpenFileDialog();
        dlg.Title = "Select OpenDiag Log File (.txt)";
        dlg.Filter = "Text/Log files (*.txt;*.log)|*.txt;*.log|All files (*.*)|*.*";
        if (dlg.ShowDialog() != DialogResult.OK) return;

        string logFile = dlg.FileName;
        string folder = Path.GetDirectoryName(logFile);
        string baseName = Path.GetFileNameWithoutExtension(logFile);
        string outTxt = Path.Combine(folder, baseName + "_summary.txt");
        string outCsv = Path.Combine(folder, baseName + "_full.csv");

        string[] lines = File.ReadAllLines(logFile, Encoding.UTF8);
        List<Record> records = new List<Record>();
        List<string> dtcEvents = new List<string>();
        string lastDtcState = "";
        string currentTime = "";

        Regex timeRx = new Regex(@"^Time:\s+([0-9:,]+)");
        Regex dtcRx = new Regex(@"^Receive:\s+(?:SWITCH\s+)?58\s+([0-9A-Fa-f\s]+)$");
        Regex dataRx = new Regex(@"^Receive:\s+(?:SWITCH\s+)?(61\s+01\s+[0-9A-Fa-f\s]+)$");

        foreach (string line in lines) {
            Match mTime = timeRx.Match(line);
            if (mTime.Success) {
                currentTime = mTime.Groups[1].Value;
                continue;
            }
            Match mDtc = dtcRx.Match(line);
            if (mDtc.Success) {
                string state = mDtc.Groups[1].Value.Trim();
                if (state != lastDtcState) {
                    string[] tokens = Regex.Split(state, @"\s+");
                    List<string> codes = new List<string>();
                    if (tokens[0] == "00") {
                        codes.Add("No errors (00)");
                    } else if (tokens.Length >= 4) {
                        for (int i = 1; i < tokens.Length - 2; i += 3) {
                            codes.Add("P" + tokens[i] + tokens[i + 1] + " (status:" + tokens[i + 2] + ")");
                        }
                    }
                    dtcEvents.Add("[" + currentTime + "] " + string.Join(", ", codes) + " | raw: " + state);
                    lastDtcState = state;
                }
                continue;
            }
            Match mData = dataRx.Match(line);
            if (mData.Success) {
                string[] hexTokens = Regex.Split(mData.Groups[1].Value.Trim(), @"\s+");
                if (hexTokens.Length >= 68) {
                    int[] b = hexTokens.Select(h => Convert.ToInt32(h, 16)).ToArray();
                    Record r = new Record {
                        Time = currentTime,
                        TOJ = Math.Round(b[6] * 0.75 - 48.0, 1),
                        RPM = b[9] * 40,
                        Speed = b[12],
                        Volt = Math.Round(5.0 + b[11] * 0.056, 2),
                        UOZ = Math.Round((b[19] - 128) * 0.5, 1),
                        TPS = Math.Round(((b[13] * 256) + b[14]) * 0.1, 1),
                        IAC = b[16],
                        O2_1 = Math.Round(b[26] * 0.00488, 3),
                        O2_2 = Math.Round(b[20] * 0.00488, 3),
                        KKor = Math.Round(((b[27] * 256) + b[28]) / 32768.0, 4),
                        InjMs = Math.Round(((b[22] * 256) + b[23]) * 0.002, 2),
                        MAF = Math.Round(((b[34] * 256) + b[35]) * 0.1, 1),
                        MafAdc = Math.Round(((b[32] * 256) + b[33]) * 0.00488, 3)
                    };
                    records.Add(r);
                }
            }
        }

        // 1. Save TXT Summary
        List<string> outLines = new List<string>();
        outLines.Add("=== BOSCH M7.9.7+ LOG SUMMARY (VAZ 2123) ===");
        outLines.Add("Source file: " + logFile);
        outLines.Add("Total frames: " + records.Count);
        if (records.Count > 0) {
            outLines.Add("Time range: " + records[0].Time + " -> " + records[records.Count - 1].Time);
            outLines.Add("Coolant Temp (TOJ): min " + records.Min(r => r.TOJ) + " C -> max " + records.Max(r => r.TOJ) + " C");
        }

        outLines.Add("\n=== 1. DTC EVENTS (SERVICE 58) ===");
        if (dtcEvents.Count > 0) outLines.AddRange(dtcEvents);
        else outLines.Add("No DTC queries/events in this log.");

        var idleFrames = records.Where(r => r.TOJ >= 80 && r.Speed == 0 && r.RPM >= 760 && r.RPM <= 960 && r.TPS <= 0.4).ToList();
        outLines.Add("\n=== 2. WARM STATIONARY IDLE SUMMARY (TOJ >= 80C, Speed=0, frames: " + idleFrames.Count + ") ===");
        if (idleFrames.Count > 0) {
            outLines.Add("Avg RPM  : " + Math.Round(idleFrames.Average(r => r.RPM), 0) + " rpm");
            outLines.Add("Avg MAF  : " + Math.Round(idleFrames.Average(r => r.MAF), 2) + " kg/h (norm 10.0 - 12.0)");
            outLines.Add("Avg KKor : " + Math.Round(idleFrames.Average(r => r.KKor), 4) + " (norm 0.95 - 1.05)");
            outLines.Add("Avg UOZ  : " + Math.Round(idleFrames.Average(r => r.UOZ), 1) + " deg (norm 8.0 - 14.0)");
            outLines.Add("Avg IAC  : " + Math.Round(idleFrames.Average(r => r.IAC), 1) + " steps (norm 24 - 32)");
        } else {
            outLines.Add("No warm stationary idle frames found.");
        }

        outLines.Add("\n=== 3. SAMPLE FRAMES ACROSS ENTIRE LOG (~80 points) ===");
        outLines.Add("Time         | TOJ  | RPM  | Spd | Volt  | UOZ  | TPS  | MAF   | Inj_ms | KKor   | O2_1  | O2_2  | IAC");
        if (records.Count > 0) {
            int step = Math.Max(1, records.Count / 80);
            for (int i = 0; i < records.Count; i += step) {
                Record r = records[i];
                outLines.Add(string.Format(CultureInfo.InvariantCulture,
                    "{0,-12} | {1,4} | {2,4} | {3,3} | {4,5} | {5,4} | {6,4} | {7,5} | {8,6} | {9,6} | {10,5} | {11,5} | {12,3}",
                    r.Time, r.TOJ, r.RPM, r.Speed, r.Volt, r.UOZ, r.TPS, r.MAF, r.InjMs, r.KKor, r.O2_1, r.O2_2, r.IAC));
            }
        }
        File.WriteAllLines(outTxt, outLines, Encoding.UTF8);

        // 2. Save Full CSV for Excel
        CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
        List<string> csvLines = new List<string>();
        csvLines.Add("Time;TOJ_C;RPM;Speed_kmh;Volt_V;UOZ_deg;TPS_pct;MAF_kgh;MAF_ADC_V;Inj_ms;KKor;O2_1_V;O2_2_V;IAC_step");
        foreach (Record r in records) {
            csvLines.Add(string.Format(ru, "{0};{1};{2};{3};{4};{5};{6};{7};{8};{9};{10};{11};{12};{13}",
                r.Time, r.TOJ, r.RPM, r.Speed, r.Volt, r.UOZ, r.TPS, r.MAF, r.MafAdc, r.InjMs, r.KKor, r.O2_1, r.O2_2, r.IAC));
        }
        File.WriteAllLines(outCsv, csvLines, new UTF8Encoding(true));

        MessageBox.Show("Done! Decoded frames: " + records.Count +
            "\n\nTXT Summary:\n" + outTxt +
            "\n\nExcel CSV (all frames):\n" + outCsv,
            "OpenDiag Log Parser", MessageBoxButtons.OK, MessageBoxIcon.Information);
        Process.Start("notepad.exe", outTxt);
    }
}