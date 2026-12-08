namespace IisOps.Core;

/// <summary>界面和接口共用的句子代号。中文是桌面端和日志里的原文，Web 按代号换成当前语言。</summary>
public static class Copy
{
    public static string Zh(string? code, params (string Key, string Value)[] args)
    {
        var text = code switch
        {
            "auth.invalid" => "邮箱或密码不对。",
            "auth.disabled" => "这个帐号已停用。",
            "user.email" => "邮箱需要包含 @，密码至少 8 位。",
            "user.password" => "密码至少 8 位。",
            "user.exists" => "这个邮箱已经有帐号。",
            "user.missing" => "没有这个用户。",
            "user.builtin" => "不能修改系统初始化的管理员。",
            "user.self" => "不能删除自己的帐号。",
            "user.lastAdmin" => "至少要留下一个启用的管理员。",
            "user.zone" => "时区无法识别。",
            "user.forbidden" => "只有管理员可以管理用户。",
            "keepalive.path" => "路径需要以 / 开头，并且不能包含 .. 。",
            "keepalive.interval" => "间隔需要在 30 秒到 24 小时之间。",
            "keepalive.missing" => "这个站点当前不在保活名单里。",
            "deploy.needDirectory" => "需要目录。",
            "deploy.needTarget" => "没有这条部署项。",
            "deploy.adminPath" => "指定部署目录需要管理员帐号。",
            "deploy.incomplete" => "有文件还没有上传完成，或路径不能用。",
            "deploy.archiveMissing" => "上传的压缩包不存在或还没有合并。",
            "deploy.needSource" => "需要上传文件，或填写压缩包路径、URL。",
            "deploy.siteMissing" => "没有这个站点。",
            "upload.chunk" => "切片超过上限。",
            "language.code" => "语言代码只能是 2 到 8 个小写字母，不能覆盖中文或英文。",
            "language.file" => "语言文件无法读取。",
            "language.placeholder" => "译文里要保留花括号占位符。",
            "language.size" => "语言文件不能超过 1 MB。",
            "package.cleaned" => "文件已清理",
            "package.remote" => "从 URL 部署，服务器没有留包",
            "package.ready" => "下载",
            _ => code ?? "",
        };
        foreach (var (key, value) in args)
        {
            text = text.Replace("{" + key + "}", value, StringComparison.Ordinal);
        }

        return text;
    }
}
