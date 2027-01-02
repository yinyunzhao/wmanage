using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace WManage;

internal sealed class LocalText
{
    private static readonly Lazy<LocalText> Shared = new(() => new LocalText());
    private readonly InferenceSession session;
    private readonly string[] alphabet;

    private LocalText()
    {
        var path = Path.Combine(AppContext.BaseDirectory,"Models","ch_PP-OCRv4_rec_infer.onnx");
        using var options = new SessionOptions { IntraOpNumThreads = 2 };
        session = new InferenceSession(path, options);
        alphabet = ["", ..session.ModelMetadata.CustomMetadataMap["character"].Split('\n'), " "];
    }

    internal static string Read(BitmapSource source)
    {
        var reader = Shared.Value;
        lock (reader) return reader.Decode(source);
    }

    private string Decode(BitmapSource source)
    {
        const int height = 48, width = 320;
        var scale = (double)height/source.PixelHeight;
        var resized = new TransformedBitmap(source,new ScaleTransform(scale,scale));
        var pixels = AutomationService.SurfacePixels(resized);
        if (resized.PixelWidth > width || resized.PixelHeight != height || resized.Format.BitsPerPixel != 32) return "";
        var values = new float[3*height*width];
        for(int y=0;y<height;y++)
        for(int x=0;x<resized.PixelWidth;x++)
        for(int c=0;c<3;c++)
            values[(c*height+y)*width+x] = pixels[4*(y*resized.PixelWidth+x)+c]/127.5f-1;
        var input = new DenseTensor<float>(values,new[]{1,3,height,width});
        using var result = session.Run([NamedOnnxValue.CreateFromTensor(session.InputNames[0],input)]);
        var output = result.First().AsTensor<float>();
        if (output.Dimensions[2]!=alphabet.Length) return "";
        var scores = output.ToArray();
        var text = new System.Text.StringBuilder();
        var last=0;
        var confidence=1f;
        for(int offset=0;offset<scores.Length;offset+=alphabet.Length)
        {
            var best=0;
            for(int c=1;c<alphabet.Length;c++)
                if(scores[offset+c]>scores[offset+best]) best=c;
            if(best!=0 && best!=last)
            {
                text.Append(alphabet[best]);
                confidence=Math.Min(confidence,scores[offset+best]);
            }
            last=best;
        }
        return confidence>=0.95 ? text.ToString().Trim() : "";
    }
}
