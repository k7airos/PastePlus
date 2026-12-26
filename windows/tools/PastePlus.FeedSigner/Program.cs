using PastePlus.Updates;
using PastePlus.App;

// 用法：
//   dotnet run --project tools/PastePlus.FeedSigner -- keygen <私钥文件>
//   dotnet run --project tools/PastePlus.FeedSigner -- sign <私钥文件> <releases.win.json>
//   dotnet run --project tools/PastePlus.FeedSigner -- digest <更新包>          程序文件的摘要，用来核对小包拼出来的结果
//   dotnet run --project tools/PastePlus.FeedSigner -- deltas <新完整包> <版本> <输出索引> <起点版本>=<小包>…
//   dotnet run --project tools/PastePlus.FeedSigner -- check-deltas <更新目录> <通道> <Update.exe> <旧版本>=<旧完整包>…
// 私钥文件只放在构建机上，绝不提交到仓库。

switch (args)
{
    case ["keygen", var keyFile]:
        if (File.Exists(keyFile))
        {
            Console.Error.WriteLine($"{keyFile} 已存在，为避免覆盖现有私钥，已取消。");
            return 1;
        }
        var (privateKey, publicKey) = FeedSignature.CreateKeyPair();
        File.WriteAllText(keyFile, privateKey);
        Console.WriteLine($"私钥已写入 {keyFile}，请妥善备份，不要提交到仓库。");
        Console.WriteLine("把下面的公钥填进 src/PastePlus.App/UpdateConfig.cs 的 PublicKey：");
        Console.WriteLine(publicKey);
        return 0;

    case ["sign", var keyFile, var feedFile]:
        var signature = FeedSignature.Sign(File.ReadAllText(keyFile), File.ReadAllBytes(feedFile));
        File.WriteAllText(feedFile + ".sig", signature);
        Console.WriteLine($"已生成 {feedFile}.sig");
        return 0;

    case ["verify", var feedFile]:
        if (!FeedSignature.Verify(UpdateConfig.PublicKey, File.ReadAllBytes(feedFile), File.ReadAllText(feedFile + ".sig")))
        {
            Console.Error.WriteLine("索引验签失败：请检查签名私钥是否对应客户端公钥。");
            return 1;
        }
        Console.WriteLine("索引验签通过，与客户端公钥一致。");
        return 0;

    case ["digest", var package]:
        Console.WriteLine(PackageContents.Digest(package));
        return 0;

    case ["deltas", var package, var version, var output, .. var deltas]:
        File.WriteAllBytes(output, DeltaIndex.Create("PastePlus", version, PackageContents.Digest(package),
            deltas.Select(delta => (delta[..delta.IndexOf('=')], delta[(delta.IndexOf('=') + 1)..]))));
        DeltaIndex.Parse(File.ReadAllBytes(output)); // 客户端读得出来才算成功
        Console.WriteLine($"已生成 {output}");
        return 0;

    case ["check-deltas", var directory, var channel, var updateExe, .. var bases]:
        await DeltaCheck.RunAsync(directory, channel, updateExe, [.. bases.Select(item => (item[..item.IndexOf('=')], item[(item.IndexOf('=') + 1)..]))]);
        return 0;

    default:
        Console.Error.WriteLine("用法：keygen <私钥文件> | sign <私钥文件> <releases.win.json> | verify <releases.win.json> | digest <更新包> | deltas <新完整包> <版本> <输出索引> <起点版本>=<小包>…");
        return 2;
}
