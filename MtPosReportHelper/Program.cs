using System.Data;
using System.Text;
using FastReport;
using FastReport.Export.PdfSimple;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MtPosReportHelper;

/// <summary>
/// One-shot CLI: load cached POS .frx, bind cart JSON, export PDF.
/// Usage: MtPosReportHelper.exe --frx path.frx --data data.json --out out.pdf
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            var opts = ParseArgs(args);
            if (opts == null)
            {
                Console.Error.WriteLine(
                    "Usage: MtPosReportHelper.exe --frx <file.frx> --data <data.json> --out <out.pdf>");
                return 2;
            }

            if (!File.Exists(opts.FrxPath))
            {
                Console.Error.WriteLine("FRX not found: " + opts.FrxPath);
                return 3;
            }
            if (!File.Exists(opts.DataPath))
            {
                Console.Error.WriteLine("Data JSON not found: " + opts.DataPath);
                return 4;
            }

            string json = File.ReadAllText(opts.DataPath, Encoding.UTF8);
            JObject root = JObject.Parse(json);

            FastReport.Utils.Config.WebMode = true;
            using Report report = new Report();
            report.Load(opts.FrxPath);

            // rptInvoicePOS ships with a designer XmlDataConnection. Opening it
            // during Prepare throws; disable it but keep child TableDataSource
            // nodes so DataBand still resolves InvoiceDetails.
            DisableDesignerConnections(report);

            DataTable details = BuildInvoiceDetailsTable(root["lines"] as JArray);
            ForceBindTables(report, details);
            EnableRegisteredDataSources(report);

            ApplyParameters(report, root);
            HideEmptyQr(report, root);

            try
            {
                ExportPdf(report, opts.OutPath);
            }
            catch (Exception firstEx)
            {
                try
                {
                    DisableDesignerConnections(report);
                    ForceBindTables(report, details);
                    EnableRegisteredDataSources(report);
                    ApplyParameters(report, root);
                    HideEmptyQr(report, root);
                    ExportPdf(report, opts.OutPath);
                }
                catch
                {
                    Console.Error.WriteLine(firstEx.ToString());
                    return 1;
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.ToString());
            return 1;
        }
    }

    private static void ExportPdf(Report report, string outPath)
    {
        report.Prepare();
        using MemoryStream ms = new MemoryStream();
        report.Export(new PDFSimpleExport(), ms);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.WriteAllBytes(outPath, ms.ToArray());
    }

    /// <summary>
    /// Stop FastReport from opening the designer Xml/MsSql connection
    /// (ConnectionString / NRE failures) without removing child tables.
    /// </summary>
    private static void DisableDesignerConnections(Report report)
    {
        try
        {
            for (int i = 0; i < report.Dictionary.Connections.Count; i++)
            {
                object conn = report.Dictionary.Connections[i];
                if (conn == null) continue;
                try
                {
                    conn.GetType().GetProperty("Enabled")?.SetValue(conn, false);
                }
                catch { }
                try
                {
                    var cs = conn.GetType().GetProperty("ConnectionString");
                    if (cs != null && cs.CanWrite)
                        cs.SetValue(conn, "");
                }
                catch { }
            }
        }
        catch
        {
            // Best-effort.
        }
    }

    /// <summary>
    /// POS .frx TableDataSource nodes have no live connection. RegisterData alone
    /// is not enough — set Table + ReferenceName on the existing source.
    /// </summary>
    private static void ForceBindTables(Report report, DataTable table)
    {
        var anon = new DataSet();
        DataTable copy = table.Copy();
        copy.TableName = table.TableName;
        anon.Tables.Add(copy);

        try { report.RegisterData(anon); } catch { }
        try { report.RegisterData(copy, copy.TableName); } catch { }

        object? src = null;
        try { src = report.GetDataSource(copy.TableName); } catch { }
        if (src == null)
        {
            try
            {
                foreach (FastReport.Data.DataSourceBase ds in report.Dictionary.DataSources)
                {
                    if (ds.Name != null &&
                        ds.Name.Contains("InvoiceDetails", StringComparison.OrdinalIgnoreCase))
                    {
                        src = ds;
                        break;
                    }
                }
            }
            catch { }
        }
        if (src == null) return;

        try
        {
            var t = src.GetType();
            t.GetProperty("Enabled")?.SetValue(src, true);
            var refProp = t.GetProperty("ReferenceName");
            if (refProp != null && refProp.CanWrite)
                refProp.SetValue(src, copy.TableName);
            var tableProp = t.GetProperty("Table");
            if (tableProp != null && tableProp.CanWrite)
                tableProp.SetValue(src, copy);
            var aliasProp = t.GetProperty("Alias");
            if (aliasProp != null && aliasProp.CanWrite &&
                string.IsNullOrWhiteSpace(Convert.ToString(aliasProp.GetValue(src))))
                aliasProp.SetValue(src, copy.TableName);
        }
        catch
        {
            // Best-effort binding for FastReport version differences.
        }
    }

    private static void EnableRegisteredDataSources(Report report)
    {
        try
        {
            for (int i = 0; i < report.Dictionary.DataSources.Count; i++)
                report.Dictionary.DataSources[i].Enabled = true;
        }
        catch
        {
            // Best-effort; Prepare will still run.
        }
    }

    private static void HideEmptyQr(Report report, JObject root)
    {
        JObject? p = root["parameters"] as JObject;
        string qr = p?["report.QRText"]?.ToString() ?? "";
        if (!string.IsNullOrWhiteSpace(qr)) return;
        try
        {
            SetObjectVisible(report, "Barcode1", false);
        }
        catch { }
        try
        {
            // Empty QR text can throw during Prepare even when hidden.
            string invoiceNo = p?["report.InvoiceNumber"]?.ToString() ?? "POS";
            if (string.IsNullOrWhiteSpace(invoiceNo)) invoiceNo = "POS";
            report.SetParameterValue("report.QRText", invoiceNo);
        }
        catch { }
    }

    private static DataTable BuildInvoiceDetailsTable(JArray? lines)
    {
        DataTable t = new DataTable("InvoiceDetails");
        string[] cols =
        {
            "Guid", "HeaderGuid", "RowIndex", "ItemGuid", "ItemName",
            "Qty", "PriceBeforeTax", "DiscountBeforeTaxAmount", "TaxID", "TaxPercentage",
            "TaxAmount", "SpecialTaxID", "SpecialTaxPercentage", "SpecialTaxAmount",
            "DiscountAfterTaxAmount", "HeaderDiscountAfterTaxAmount", "FreeQty", "TotalQTY",
            "ServiceBeforeTax", "ServiceTaxAmount", "ServiceAfterTax", "TotalLine",
            "BranchID", "StoreID", "CompanyID", "InvoiceTypeID", "IsCounted",
            "InvoiceDate", "BusinessPartnerID", "ItemBatchsGuid",
        };
        foreach (string c in cols)
            t.Columns.Add(c, typeof(object));

        if (lines == null) return t;

        foreach (JToken lineTok in lines)
        {
            if (lineTok is not JObject line) continue;
            DataRow row = t.NewRow();
            foreach (string c in cols)
            {
                JToken? v = line[c] ?? line[ToCamel(c)];
                row[c] = v == null || v.Type == JTokenType.Null ? DBNull.Value : Coerce(v);
            }
            t.Rows.Add(row);
        }
        return t;
    }

    private static string ToCamel(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        return char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    private static object Coerce(JToken v)
    {
        return v.Type switch
        {
            JTokenType.Integer => v.Value<long>(),
            JTokenType.Float => v.Value<decimal>(),
            JTokenType.Boolean => v.Value<bool>(),
            JTokenType.String => v.Value<string>() ?? "",
            _ => v.ToString(Formatting.None),
        };
    }

    private static void ApplyParameters(Report report, JObject root)
    {
        JObject? p = root["parameters"] as JObject;
        if (p == null) return;

        foreach (var prop in p.Properties())
        {
            try
            {
                string name = prop.Name;
                JToken val = prop.Value;
                if (val.Type == JTokenType.Null) continue;
                if (val.Type == JTokenType.Float || val.Type == JTokenType.Integer)
                    report.SetParameterValue(name, val.ToObject<object>());
                else if (val.Type == JTokenType.Boolean)
                    report.SetParameterValue(name, val.Value<bool>());
                else
                    report.SetParameterValue(name, val.ToString());
            }
            catch
            {
                // Ignore unknown / missing report parameters.
            }
        }

        decimal packing = NumParam(p, "report.PackingAmount");
        decimal discount = NumParam(p, "report.RoundingDiscount");
        bool showAdj = packing > 0 || discount > 0;
        SetVisible(report, "TxtAdjustmentLabel", showAdj);
        SetVisible(report, "TxtAdjustmentValue", showAdj);
        SetVisible(report, "TxtGrandTotalLabel", showAdj);
        SetVisible(report, "TxtGrandTotalValue", showAdj);

        string? logoB64 = root.Value<string>("companyLogoBase64");
        if (!string.IsNullOrWhiteSpace(logoB64))
        {
            try
            {
                byte[] bytes = Convert.FromBase64String(logoB64);
                using MemoryStream ms = new MemoryStream(bytes);
                System.Drawing.Image img = System.Drawing.Image.FromStream(ms);
                if (report.FindObject("CompanyLogo") is FastReport.PictureObject logo)
                    logo.Image = img;
                report.SetParameterValue("Standerd.Logo", img);
            }
            catch
            {
                // Logo is optional.
            }
        }
    }

    private sealed class Options
    {
        public string FrxPath { get; init; } = "";
        public string DataPath { get; init; } = "";
        public string OutPath { get; init; } = "";
    }

    private static Options? ParseArgs(string[] args)
    {
        string frx = "", data = "", output = "";
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string next = i + 1 < args.Length ? args[i + 1] : "";
            if (a is "--frx" or "-frx") { frx = next; i++; }
            else if (a is "--data" or "-data") { data = next; i++; }
            else if (a is "--out" or "-out") { output = next; i++; }
        }
        if (string.IsNullOrWhiteSpace(frx) || string.IsNullOrWhiteSpace(data) || string.IsNullOrWhiteSpace(output))
            return null;
        return new Options { FrxPath = frx, DataPath = data, OutPath = output };
    }

    private static decimal NumParam(JObject p, string name)
    {
        JToken? v = p[name];
        if (v == null || v.Type == JTokenType.Null) return 0;
        if (v.Type == JTokenType.Float || v.Type == JTokenType.Integer)
            return v.Value<decimal>();
        decimal.TryParse(v.ToString(), out decimal n);
        return n;
    }

    private static void SetVisible(Report report, string objectName, bool visible)
    {
        SetObjectVisible(report, objectName, visible);
    }

    private static void SetObjectVisible(Report report, string objectName, bool visible)
    {
        try
        {
            var obj = report.FindObject(objectName);
            if (obj == null) return;
            obj.GetType().GetProperty("Visible")?.SetValue(obj, visible);
        }
        catch
        {
        }
    }
}
