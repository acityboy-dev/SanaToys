using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SanaToys.StackChan;

public static class Protocol
{
    public static readonly Guid Service = new("e2e5e5e0-1234-5678-1234-56789abcdef0");
    public static readonly Guid SetupService = new("e2e5e5ff-1234-5678-1234-56789abcdef0");
    public static Guid Characteristic(int channel) => new($"e2e5e5e{channel}-1234-5678-1234-56789abcdef0");

    public static string Motion(int yawDegrees, int pitchDegrees, int speed)
    {
        if (yawDegrees is < -120 or > 120 || pitchDegrees is < 5 or > 85 || speed is < 100 or > 800)
            throw new ArgumentOutOfRangeException(nameof(yawDegrees), "허용 범위를 벗어난 움직임입니다.");
        return JsonSerializer.Serialize(new
        {
            type = "bleMotion",
            yawServo = new { angle = yawDegrees * 10, speed },
            pitchServo = new { angle = pitchDegrees * 10, speed }
        });
    }

    public static readonly string[] Faces = ["기본", "기쁨", "화남", "슬픔", "졸림", "윙크"];

    public static string Face(int index, int gazeX = 0, int gazeY = 0)
    {
        if (index < 0 || index >= Faces.Length || Math.Abs(gazeX) > 100 || Math.Abs(gazeY) > 100)
            throw new ArgumentOutOfRangeException(nameof(index));
        var (weight, rotation, mouth) = index switch
        {
            1 => (72, 1550, 40), 2 => (70, 450, 0), 3 => (70, -400, 0),
            4 => (35, -50, 0), _ => (100, 0, 0)
        };
        object Feature(int w, int r) => new { x = gazeX, y = gazeY, rotation = r, weight = w, size = 0 };
        return JsonSerializer.Serialize(new
        {
            type = "bleAvatar",
            leftEye = Feature(weight, rotation),
            rightEye = Feature(index == 5 ? 0 : weight, -rotation),
            mouth = new { x = 0, y = 0, rotation = 0, weight = mouth, size = 0 }
        });
    }

    /// <summary>BLE 설정 채널(3): 구 PC 모드 패치 펌웨어의 pc_mode 플래그를 끕니다. 켜져 있으면 AI Agent가 즉시 종료됩니다.</summary>
    public static string PcModeOff() => JsonSerializer.Serialize(new { cmd = "setPcMode", data = new { enabled = false, serverUrl = "" } });

    public static string Rgb(string left, string right)
    {
        if (!Regex.IsMatch(left, "^#[0-9A-Fa-f]{6}$") || !Regex.IsMatch(right, "^#[0-9A-Fa-f]{6}$"))
            throw new ArgumentException("색상은 #RRGGBB 형식으로 입력해 주세요.");
        return JsonSerializer.Serialize(new
        {
            leftRgbColor = left, leftRgbDuration = 0.3,
            rightRgbColor = right, rightRgbDuration = 0.3
        });
    }

    public static IEnumerable<byte[]> Frames(string json, int payload)
    {
        var data = Encoding.UTF8.GetBytes(json);
        if (data.Length is 0 or > 4096 || payload < 20) throw new ArgumentOutOfRangeException(nameof(payload));
        if (data.Length <= payload) { yield return data; yield break; }
        int chunk = payload - 10, count = (data.Length + chunk - 1) / chunk;
        for (int i = 0; i < count; i++)
        {
            int length = Math.Min(chunk, data.Length - i * chunk);
            var frame = new byte[length + 10];
            frame[0] = 0xAA; frame[1] = 0x55; frame[2] = 0xC3; frame[3] = 1;
            frame[4] = (byte)(i >> 8); frame[5] = (byte)i;
            frame[6] = (byte)(count >> 8); frame[7] = (byte)count;
            frame[8] = (byte)(data.Length >> 8); frame[9] = (byte)data.Length;
            Array.Copy(data, i * chunk, frame, 10, length);
            yield return frame;
        }
    }
}
