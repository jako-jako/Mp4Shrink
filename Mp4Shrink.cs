// Windows同梱の csc.exe でビルドするため、C# 5 の文法だけを使う($"" や out var は不可)
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

static class Program
{
    const uint AudioBitrate = 128000;
    const double MinVideoBitrate = 150000;
    const double MaxVideoBitrate = 50000000;
    const int MaxAttempts = 3;

    static int Main(string[] args)
    {
        double targetMb;
        if (args.Length < 2 || args.Length > 3 || !double.TryParse(args[1], out targetMb)
            || !(targetMb > 0) || double.IsInfinity(targetMb))
        {
            Console.WriteLine("使い方: Mp4Shrink <入力.mp4> <目標MB> [最大の短辺px]");
            Console.WriteLine("例:     Mp4Shrink movie.mp4 25");
            Console.WriteLine("        Mp4Shrink movie.mp4 25 720");
            return 1;
        }

        uint maxShortSide = uint.MaxValue; // 省略時は縮小しない
        if (args.Length == 3 && (!uint.TryParse(args[2], out maxShortSide) || maxShortSide < 144))
        {
            Console.WriteLine("短辺pxは144以上の整数で指定してください。");
            return 1;
        }

        if (!File.Exists(args[0]))
        {
            Console.WriteLine("ファイルが見つかりません: " + args[0]);
            return 1;
        }

        using (var cts = new CancellationTokenSource())
        {
            // Ctrl+C では即終了せず、途中ファイルを消してから終わる
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; cts.Cancel(); };
            return ShrinkAsync(Path.GetFullPath(args[0]), targetMb * 1024 * 1024, maxShortSide, cts.Token)
                .GetAwaiter().GetResult();
        }
    }

    static async Task<int> ShrinkAsync(string inputPath, double targetBytes, uint maxShortSide, CancellationToken token)
    {
        StorageFile output = null;
        bool completed = false;
        try
        {
            var input = await StorageFile.GetFileFromPathAsync(inputPath);
            var props = await input.Properties.GetVideoPropertiesAsync();
            var source = await MediaEncodingProfile.CreateFromFileAsync(input);

            double seconds = props.Duration.TotalSeconds;
            if (seconds <= 0 || source.Video == null || source.Video.Width == 0 || source.Video.Height == 0)
            {
                Console.WriteLine("動画の情報を読み取れませんでした。");
                return 1;
            }

            long inputSize = new FileInfo(inputPath).Length;
            if (targetBytes >= inputSize)
            {
                Console.WriteLine("元のファイルがすでに目標サイズ以下です。");
                return 0;
            }

            // 目標サイズ ÷ 長さ = 使えるビットレート。誤差を見込んで5%余裕を取る
            double audioBitrate = source.Audio == null ? 0 : AudioBitrate;
            double videoBitrate = Math.Min(targetBytes * 8 * 0.95 / seconds - audioBitrate, MaxVideoBitrate);
            if (videoBitrate < MinVideoBitrate)
            {
                double minMb = (MinVideoBitrate + audioBitrate) * seconds / 8 / 0.95 / 1048576;
                Console.WriteLine("動画の長さに対して目標サイズが小さすぎます。{0:F1} MB 以上を指定してください。",
                    Math.Ceiling(minMb * 10) / 10);
                return 1;
            }

            var profile = CreateProfile(props.Width, props.Height, source, maxShortSide);

            // 元ファイルは変更せず、同じフォルダーに別名で保存
            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(inputPath));
            output = await folder.CreateFileAsync(
                Path.GetFileNameWithoutExtension(inputPath) + "_small.mp4",
                CreationCollisionOption.GenerateUniqueName);

            long outputSize = long.MaxValue;
            for (int attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                profile.Video.Bitrate = (uint)videoBitrate;
                Console.WriteLine("{0}x{1}, 映像 {2} kbps で変換します",
                    profile.Video.Width, profile.Video.Height, profile.Video.Bitrate / 1000);

                var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
                var prepared = await transcoder.PrepareFileTranscodeAsync(input, output, profile);
                if (!prepared.CanTranscode)
                {
                    Console.WriteLine("この動画は変換できません: " + prepared.FailureReason);
                    return 1;
                }

                var job = prepared.TranscodeAsync();
                job.Progress = (s, percent) => Console.Write("\r{0:F0}%   ", percent);
                using (token.Register(job.Cancel)) await job;
                Console.WriteLine("\r100%   ");

                long previousSize = outputSize;
                outputSize = new FileInfo(output.Path).Length;
                if (outputSize <= targetBytes || attempt == MaxAttempts) break;
                // 画質の下限に達していて、ビットレートを下げても縮まないなら打ち切る
                if (outputSize > previousSize * 0.98) break;

                // エンコーダーが指定ビットレートを超えた分だけ下げてやり直す
                double next = (videoBitrate + audioBitrate) * (targetBytes / outputSize) * 0.97 - audioBitrate;
                if (next < MinVideoBitrate) break;
                videoBitrate = next;
                Console.WriteLine("目標を超えたため({0:F1} MB)、ビットレートを下げて再変換します", outputSize / 1048576.0);
            }

            completed = true;
            Console.WriteLine("完了: {0:F1} MB -> {1:F1} MB", inputSize / 1048576.0, outputSize / 1048576.0);
            Console.WriteLine(output.Path);
            if (outputSize > targetBytes)
            {
                Console.WriteLine("目標サイズに収まりませんでした。短辺pxを指定して縮小すると収まりやすくなります。");
                return 2;
            }
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("\n中止しました。");
            return 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("\n失敗しました: " + ex.Message);
            return 1;
        }
        finally
        {
            if (output != null && !completed)
            {
                try { File.Delete(output.Path); } catch { /* 途中ファイルの削除に失敗しても無視 */ }
            }
        }
    }

    static MediaEncodingProfile CreateProfile(uint width, uint height, MediaEncodingProfile source, uint maxShortSide)
    {
        // 既定は元の縦横サイズのまま。短辺pxの指定時だけ縦横比を保って縮小する
        double scale = Math.Min(1.0, (double)maxShortSide / Math.Min(width, height));

        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
        profile.Video.Width = Even(width * scale);
        profile.Video.Height = Even(height * scale);
        if (source.Video.FrameRate.Numerator > 0 && source.Video.FrameRate.Denominator > 0)
        {
            profile.Video.FrameRate.Numerator = source.Video.FrameRate.Numerator;
            profile.Video.FrameRate.Denominator = source.Video.FrameRate.Denominator;
        }
        if (source.Audio == null) profile.Audio = null;
        else profile.Audio.Bitrate = AudioBitrate;
        return profile;
    }

    // H.264のため偶数にそろえる
    static uint Even(double v)
    {
        return Math.Max(2, (uint)Math.Round(v / 2) * 2);
    }
}

// WinRTの非同期処理を await できるようにする。
// 標準の拡張メソッド(System.Runtime.WindowsRuntime.dll)はビルドにWindows SDKが要るため自前で用意する
static class WinRtAwait
{
    public static TaskAwaiter<T> GetAwaiter<T>(this IAsyncOperation<T> operation)
    {
        var tcs = new TaskCompletionSource<T>();
        operation.Completed = (op, status) => Finish(tcs, status, op.GetResults);
        return tcs.Task.GetAwaiter();
    }

    public static TaskAwaiter<bool> GetAwaiter(this IAsyncActionWithProgress<double> action)
    {
        var tcs = new TaskCompletionSource<bool>();
        action.Completed = (op, status) => Finish(tcs, status, () => { op.GetResults(); return true; });
        return tcs.Task.GetAwaiter();
    }

    static void Finish<T>(TaskCompletionSource<T> tcs, AsyncStatus status, Func<T> getResults)
    {
        if (status == AsyncStatus.Canceled)
        {
            tcs.TrySetCanceled();
            return;
        }
        try { tcs.TrySetResult(getResults()); } // 失敗時は GetResults が例外を投げる
        catch (Exception ex) { tcs.TrySetException(ex); }
    }
}
