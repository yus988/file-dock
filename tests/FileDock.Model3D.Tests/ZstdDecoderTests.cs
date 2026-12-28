using System.Text;
using FileDock.Model3D.IO;

namespace FileDock.Model3D.Tests;

public class ZstdDecoderTests
{
    // どれも、テストのために作った文字列を圧縮したもの
    private const string Hello = "KLUv/SAb2QAARmlsZURvY2sg44GuIHpzdGQg44Gu6Kmm6aiT";

    /// <summary>Lines() を強く圧縮したもの（表を全部書く・チェックサム付き）。</summary>
    private const string LinesStrong = "KLUv/WQZCk0aANpaHAoPsKU5DMNEu7u7t4QwO8wlowCcAJkAZd/QVr3MJpJ5qF3o7CDSpYlJ5IHIPqLN5GpMY3yGlok7xu5czZk6TNQXtU1dV5OMPRK3CB1ivNKYYnIQoo9sI6+JKUhP"
        + "nC3RHiFzw2xG9RBDn21hLrmp8pS3VOQo3W3MLA8N9UVsc1dpYjxdCFBw6yAwwSWXgARLJ4EIjgOBBtM+gMFCGxCCTy6AgikmYIKnDyDBxAWI4DuABssFGMwJhOBwCFGTRD0ytcjVIWNX"
        + "4qbQQYzfjW2Ti2gKsifIJSaOIN04m9EeQubbbLt6DU21p2GWyh0NueXNihxK9x2zXV6hJkY8nFtYOsi47GTrwJJv6XZctClQ6AmUQGAiEJAbSJzfIRBgsHxzO1ycTp675YjHTe9RzDs5"
        + "nNBH2+KSTlbyWC3WwxjXStPmDhZfqK28Yqaie0pkKd5RIbfkZoU5BLdhZuUOlY/lbazIxd7ExjwsF4Y6GHE5N1k6kPHd7dZVMoVKn9BYQmlHqNANPZmhcQidfhO371qm43NhOR4n924e"
        + "8XDTb4rtk0toMtpjsZj0sJJrrWk9GOO7tD13xVShniqXijmK7pbILN6hQr7ltsNc20RDD1UXMjtI5lI76exApO+JbfIim4boGZNlGscY79CcuMPcV9tTV59sU1zT6YjP3XJyHO+FeTzc"
        + "8n3bxGs6GcVjJ4sJHUa7FtOkByv5bm33YkxVempuqYijQt0qZ8Uciu5bZJt3hUwk91CYheygoUvVSWYHkvlut88u0jQTz5DLkB1DdMdkTuMwxm/ajrsmuXpkapGoQ6KuTE25OsjYd9w2"
        + "XcYpGk+YLEF0BNkNcsbEIUjfZ9vtJTPV7Gl16dBRC4EdqCEIAYK0r7W/AeFq1IXGEfDkdQio0RdkERZ6AyeaBTcqYG0QeKwku2d5YyIBZoSBtmxfzsGV+0NJQnQrSBLvn0hPPg/wn3YQ"
        + "U6mUJfEqNIENDcGLnkHcxnTqYexxGHyXmCJylRI20h1ex8qjUEg0BsFegr2L+ZjRGIifGgz8jaVk1boNpZpdWi/5VWA/5k5GOqa3SW2k2QgdNIazRL1IzRs+engcrZov4m02LiDwOwmq"
        + "9KAD+NXdmueNqgLhcnSd";

    /// <summary>Lines() を軽く圧縮したもの（展開後の大きさを書かない）。</summary>
    private const string LinesFast = "KLUv/QAQJSMAqlOoCQ7QtQEAIO6llb0zIB0ECpkAlACUABN1xBvRgBhFLCJSaHWII3TiTXQQ4wTUCBQcaA1ZafhQuc5Uxv1c6iGF2jSmqldWswukJYxQV0nOOkIK/StCvVBCzWrwhlD1"
        + "rBZUMNf6lE4J9XU+lbr+jFCh+m48QE+kRlfwallK75gVelAxKRRMb07ovDYlVBrmQ209OnSqxgi9KWCFlrRIofQSJ7TcoYRehQ+dng51zQiNRvyY9jTGJyaZmCOmlJgnMT1ihojFJIs5"
        + "IabczdtN34y66SbNzZGbcvO+6bgZZ5tNsjllU8jmx6bFZti2SWFzLkyxMB+mK8yg8IRJEuaEKQ43wr1z7aLg3Lop3RwvR/8YPlYc6YxjBowvo8kYYxUj3Ti2MP4AbYABAKsAiQBngAD+"
        + "gDZgBOgVyYoDqoqnoqcYUqwXycWU+HmfNp8BfFb55HN8ivj8fdo+I3xW3OIcEKdUnKc4HWdInPW445yIU868XcG1zqWLzlWuP5/pODPOzDIzycwpM4VszLSYGWaWrWHmHDDFgHlguoAZ"
        + "BMwaYJIAc4ApBgFMX5lh5XKrzKEyZUrKdJnhMivKpCNzjEyhItNEZgyZJWQSuSZTgm5M25hhVo1JNObMmCLjpNCp3tmdAu78naY7o3L/RX2N69nNzgB2VtnJzhk7Rez8zXZG2FngJAMF"
        + "4JQC5wmcBmcIOOvgJINzApxS561AnVF1FtXLKnXK67wr6gw6y+gkQOcUnUJ0noTOOJ1lOinonHkN1JxBc9ZJMud8TvGcjzktZ5gUyEvOITlFLnL6coblJA35b7WfAn6+fpp+xs+S/z/H"
        + "f4EWqCEIhzFxqZH2M2GEhBCHgvoRQLCsHohKo8CHmbXqygQ1EE9ZFJEojHh1wbD1EK6cKflH5Prrun5J88NkMJqdnogzjAljTTxHSoRiju/XTofqKDgAgVatiA/Dc5+vUwb1hkf24e55"
        + "jiiEU/eTK76c6YNKiroWgA7f5F0tzn2yT/ughzETb5OtnSJ8ikqjxVaUpjtImxuhuawWml1FYadiaidVHflEKRSAIntjM3EDtsHZIiZdg5Up4pRJ0ojs1+qz6iGBvTgaCKI/gAsMSXzl"
        + "BEzM3RVr0Rwx1AVhb9rc0pS0Iqr85bqYHbFhsR1lp09E2buEuSafAyVC/cX3a6dDdRQcgCAVSxQ81Oe4X6GH6Y0bwYfY63IyCKfuJ1d8ObMAFSxo71wlwzUn1BOd4L+9XNGk2WZ1ipIo"
        + "/xh2na2NfVYIKkGj6smZQKUgdRfphp+g74H8Gf2+v/rAfBS+cvv1TM+ZJueJNWC/m6uS/DYlLQnH/9iFDMEY2RpzYe0ycD+pF63B1mtyOa0S1mMVUOno8Cl50tIjwbUREi2hA0j3yk2V"
        + "c3GLaSk7gglgYL8TJ0+oNEY3iHRVfKFyfQzrGh3Bnv2kFgjYYKsLC97BFuzCUd8EHuYFgzUpBISfqi/oLMUGOFyM8NsSozExLDPAgWe97jw3WBU=";

    /// <summary>0 が 30 万個（複数のブロック、同じ値の繰り返し）。</summary>
    private const string Zeros = "KLUv/aDgkwQAVAAAEAAAAQD7/znAAgIAEAADnwQA";

    private static byte[] Lines()
    {
        var s = new StringBuilder();
        for (var i = 0; i < 300; i++) s.Append($"{i} {i * i % 97} v{i % 7}\n");
        return Encoding.ASCII.GetBytes(s.ToString());
    }

    private static byte[] Decode(params byte[][] parts)
    {
        using var decoder = new ZstdDecoder(new MemoryStream(parts.SelectMany(p => p).ToArray()));
        var output = new MemoryStream();
        decoder.CopyTo(output, 777);
        return output.ToArray();
    }

    private static byte[] Bytes(string base64) => Convert.FromBase64String(base64);

    [Fact]
    public void Decodes_known_frames()
    {
        Assert.Equal("FileDock の zstd の試験", Encoding.UTF8.GetString(Decode(Bytes(Hello))));
        Assert.Equal(Lines(), Decode(Bytes(LinesStrong)));
        Assert.Equal(Lines(), Decode(Bytes(LinesFast)));
        Assert.Equal(new byte[300_000], Decode(Bytes(Zeros)));
    }

    [Fact]
    public void Frames_are_joined_and_skippable_frames_are_ignored()
    {
        byte[] skippable = [0x5E, 0x2A, 0x4D, 0x18, 3, 0, 0, 0, 9, 9, 9];
        Assert.Equal([.. Lines(), .. Lines()], Decode(skippable, Bytes(LinesStrong), skippable, Bytes(LinesFast), skippable));
    }

    [Fact]
    public void Truncated_input_is_reported()
    {
        var data = Bytes(LinesStrong);
        for (var n = 1; n < data.Length; n += 7) Assert.Throws<InvalidDataException>(() => Decode(data[..n]));
    }

    [Fact]
    public void Broken_input_never_throws_anything_else()
    {
        var random = new Random(1);
        foreach (var text in new[] { LinesStrong, LinesFast, Zeros })
        {
            for (var i = 0; i < 600; i++)
            {
                var data = Bytes(text);
                for (var k = random.Next(1, 5); k > 0; k--) data[random.Next(4, data.Length)] = (byte)random.Next(256);
                try
                {
                    using var decoder = new ZstdDecoder(new MemoryStream(data));
                    var buffer = new byte[4096];
                    for (var total = 0; total < 2_000_000;)
                    {
                        var n = decoder.Read(buffer);
                        if (n == 0) break;
                        total += n;
                    }
                }
                catch (InvalidDataException)
                {
                    // 壊れていると分かればよい
                }
            }
        }
    }
}
