using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;

namespace HousingScout.Automation;

/// <summary>
/// 手順（イテレータ）を毎フレーム1ステップずつ進める実行器。
/// yield return null で次のフレーム、yield return IEnumerator でサブ手順を実行します。
/// </summary>
internal sealed class Runner : IDisposable
{
    private readonly Stack<IEnumerator> stack = new();
    private readonly List<Action> cleanups = new();

    public bool Running => stack.Count > 0;
    public string TaskName { get; private set; } = string.Empty;
    public string Status { get; set; } = "待機中";
    public List<string> Messages { get; } = new();

    public Runner() => Plugin.Framework.Update += Tick;

    public void Start(string name, IEnumerator routine)
    {
        if (Running)
        {
            Report("すでに実行中です。先に停止してください。");
            return;
        }

        TaskName = name;
        Messages.Clear();
        stack.Push(routine);
    }

    /// <summary>停止・終了時に必ず実行する後始末を登録します。</summary>
    public void OnExit(Action cleanup)
    {
        if (!cleanups.Contains(cleanup))
            cleanups.Add(cleanup);
    }

    public void Report(string message)
    {
        Messages.Add($"{DateTime.Now:HH:mm:ss} {message}");
        Plugin.Chat.Print($"[HS] {message}");
        Plugin.Log.Information(message);
    }

    public void Stop(string reason)
    {
        if (!Running)
            return;

        stack.Clear();
        for (var i = cleanups.Count - 1; i >= 0; i--)
        {
            try
            {
                cleanups[i]();
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning(ex, "cleanup failed");
            }
        }

        cleanups.Clear();
        Status = "待機中";
        Report(reason);
    }

    private void Tick(IFramework framework)
    {
        if (!Running)
            return;

        if (!Plugin.ClientState.IsLoggedIn)
        {
            Stop("ログアウトしたため停止しました。");
            return;
        }

        try
        {
            var current = stack.Peek();
            if (!current.MoveNext())
            {
                if (stack.Count == 1)
                    Stop($"「{TaskName}」が終了しました。");
                else
                    stack.Pop();
            }
            else if (current.Current is IEnumerator child)
            {
                stack.Push(child);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "automation failed");
            // 自前のエラー（InvalidOperationException に日本語の説明を入れたもの）以外は、場所も出す
            var where = ex.StackTrace?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains("HousingScout")) ?? string.Empty;
            Stop(where.Length > 0 && ex.GetType() != typeof(InvalidOperationException) || ex.Message.StartsWith("Operation is not valid")
                ? $"エラーで停止しました: {ex.GetType().Name}: {ex.Message} [{where}]（Status: {Status}）"
                : $"エラーで停止しました: {ex.Message}");
        }
    }

    public void Dispose()
    {
        Stop("プラグインを終了します。");
        Plugin.Framework.Update -= Tick;
    }
}
