using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Linq;
using System.Text;

internal static class PublishPdfX3
{
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr handle, uint flags);

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length != 3 || Process.GetProcessesByName("CorelDRW").Length != 0) {
            Console.Error.WriteLine("Provide a scratch CDR, output PDF path and macro project name with CorelDRAW closed.");
            return 2;
        }
        dynamic app = null;
        dynamic doc = null;
        try {
            app = Activator.CreateInstance(Type.GetTypeFromProgID("CorelDRAW.Application.13", true));
            app.Visible = true;
            app.InitializeVBA();
            string sourcePath = Path.GetFullPath(args[0]);
            string file = Path.GetFullPath(args[1]);
            string project = args[2];
            byte[] source = File.ReadAllBytes(sourcePath);
            doc = app.OpenDocument(sourcePath);
            doc.Activate();
            string result = Convert.ToString(app.GMSManager.RunMacro(project, "GlyphOrderX3.PublishGlyphOrderPDFTo", file));
            Require(result == "ok" && File.Exists(file), "PDF publishing failed: " + result);
            byte[] pdf = File.ReadAllBytes(file);
            Require(pdf.Length >= 5 && Encoding.ASCII.GetString(pdf, 0, 5) == "%PDF-",
                "The export did not write a PDF.");
            Require((int)app.Documents.Count == 1 &&
                String.Equals((string)app.ActiveDocument.FullFileName, sourcePath, StringComparison.OrdinalIgnoreCase),
                "The export left a temporary drawing open or changed the active drawing.");
            string retry = Convert.ToString(app.GMSManager.RunMacro(project, "GlyphOrderX3.PublishGlyphOrderPDFTo", file));
            Require(retry == "The PDF already exists." && pdf.SequenceEqual(File.ReadAllBytes(file)),
                "The batch export did not protect an existing PDF.");
            Require(!(bool)doc.Dirty && source.SequenceEqual(File.ReadAllBytes(sourcePath)),
                "The export changed the source drawing.");
            Console.WriteLine("PASS PDF output, automation status, overwrite protection and untouched CDR.");
            return 0;
        } catch (Exception ex) {
            Console.Error.WriteLine(ex);
            return 1;
        } finally {
            if ((object)doc != null) {
                try {
                    doc.Dirty = false;
                    doc.Close();
                } catch (COMException e) { Console.Error.WriteLine("Scratch close: " + e.Message); }
                Marshal.FinalReleaseComObject((object)doc);
            }
            if ((object)app != null) {
                try {
                    IntPtr window = GetAncestor(new IntPtr((int)app.AppWindow.Handle), 2);
                    if (app.Documents.Count == 0) PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
                } catch (COMException e) { Console.Error.WriteLine("Scratch application close: " + e.Message); }
            }
        }
    }
    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
