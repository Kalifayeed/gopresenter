using System;
using System.IO;

namespace PptTest
{
    class PptRunner
    {
        public static void RunPptTest(string[] args)
        {
            try
            {
                Type pptType = Type.GetTypeFromProgID("PowerPoint.Application");
                if (pptType == null)
                {
                    Console.WriteLine("PowerPoint is not installed.");
                    return;
                }
                
                dynamic pptApp = Activator.CreateInstance(pptType);
                // msoFalse = 0
                dynamic presentation = pptApp.Presentations.Open(@"C:\Users\admin\Documents\ratc\GoPresenter\TempTest\test.pptx", 0, 0, 0);
                
                int slidesCount = presentation.Slides.Count;
                Console.WriteLine("Slides count: " + slidesCount);
                
                string tempPath = Path.Combine(Path.GetTempPath(), "GoPresenter_PPT_Extract");
                Directory.CreateDirectory(tempPath);
                
                for (int i = 1; i <= slidesCount; i++)
                {
                    string outPath = Path.Combine(tempPath, $"slide_{i}.jpg");
                    presentation.Slides[i].Export(outPath, "JPG", 800, 600);
                    Console.WriteLine("Exported " + outPath);
                }
                
                presentation.Close();
                pptApp.Quit();
                Console.WriteLine("Done.");
            }
            catch (Exception ex)
            {
                Console.WriteLine("Error: " + ex.Message);
            }
        }
    }
}
