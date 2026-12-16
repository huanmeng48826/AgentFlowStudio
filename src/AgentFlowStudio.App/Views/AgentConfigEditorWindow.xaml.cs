using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using AgentFlowStudio.Core.Models;
using Microsoft.Win32;

namespace AgentFlowStudio.App.Views;

public partial class AgentConfigEditorWindow : Window
{
    public string SavedFilePath { get; private set; } = string.Empty;

    public AgentConfigEditorWindow(
        string stepTitle,
        string defaultFileName,
        string defaultSystemPrompt,
        string? existingPath,
        GlobalApiSettings globalApi)
    {
        InitializeComponent();
        TitleText.Text = $"为「{stepTitle}」配置内置真 Agent (.json)";

        var agentsDir = Path.Combine(AppContext.BaseDirectory, "Agents");
        Directory.CreateDirectory(agentsDir);

        AgentProfileJson? loaded = null;
        if (!string.IsNullOrWhiteSpace(existingPath) &&
            File.Exists(existingPath) &&
            Path.GetExtension(existingPath).Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                loaded = JsonSerializer.Deserialize<AgentProfileJson>(
                    File.ReadAllText(existingPath, Encoding.UTF8),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                SavePathBox.Text = existingPath;
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(SavePathBox.Text))
        {
            SavePathBox.Text = Path.Combine(agentsDir, defaultFileName);
        }

        NameBox.Text = loaded?.Name ?? stepTitle;
        ProviderCombo.SelectedIndex = ParseProviderIndex(loaded?.Provider, globalApi.Provider);
        BaseUrlBox.Text = loaded?.BaseUrl ?? (string.IsNullOrWhiteSpace(globalApi.BaseUrl) ? "https://api.deepseek.com/v1" : globalApi.BaseUrl);
        ApiKeyBox.Text = loaded?.ApiKey ?? globalApi.ApiKey;
        ModelBox.Text = loaded?.Model ?? (string.IsNullOrWhiteSpace(globalApi.Model) ? "deepseek-chat" : globalApi.Model);
        SystemPromptBox.Text = string.IsNullOrWhiteSpace(loaded?.SystemPrompt) ? defaultSystemPrompt : loaded!.SystemPrompt;
    }

    private static int ParseProviderIndex(string? provider, ApiProvider fallback)
    {
        if (string.IsNullOrWhiteSpace(provider)) return (int)fallback;
        return provider.Trim().ToLowerInvariant() switch
        {
            "anthropic" or "claude" => 1,
            "gemini" or "google" => 2,
            _ => 0
        };
    }

    private void OnPresetDeepSeek(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = 0;
        BaseUrlBox.Text = "https://api.deepseek.com/v1";
        ModelBox.Text = "deepseek-chat";
    }

    private void OnPresetGemini(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = 2;
        BaseUrlBox.Text = "https://generativelanguage.googleapis.com";
        ModelBox.Text = "gemini-2.5-pro";
    }

    private void OnPresetAnthropic(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = 1;
        BaseUrlBox.Text = "https://api.anthropic.com";
        ModelBox.Text = "claude-sonnet-4-20250514";
    }

    private void OnPresetOpenAi(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = 0;
        BaseUrlBox.Text = "https://api.openai.com/v1";
        ModelBox.Text = "gpt-4o";
    }

    private void OnPresetSiliconFlow(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = 0;
        BaseUrlBox.Text = "https://api.siliconflow.cn/v1";
        ModelBox.Text = "deepseek-ai/DeepSeek-V3";
    }

    private void OnPresetOllama(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = 0;
        BaseUrlBox.Text = "http://localhost:11434/v1";
        ModelBox.Text = "qwen2.5-coder:14b";
        ApiKeyBox.Text = "ollama";
    }

    private void OnBrowseSavePath(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "选择 Agent 配置文件保存位置",
            Filter = "Agent 配置文件 (*.json)|*.json",
            FileName = Path.GetFileName(SavePathBox.Text)
        };

        var dir = Path.GetDirectoryName(SavePathBox.Text);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            dialog.InitialDirectory = dir;
        }

        if (dialog.ShowDialog() == true)
        {
            SavePathBox.Text = dialog.FileName;
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var savePath = SavePathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(savePath))
        {
            MessageBox.Show("请填写 .json 文件保存路径。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!savePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            savePath += ".json";
        }

        var providerStr = ProviderCombo.SelectedIndex switch
        {
            1 => "anthropic",
            2 => "gemini",
            _ => "openai"
        };

        var profile = new AgentProfileJson
        {
            Name = NameBox.Text.Trim(),
            Provider = providerStr,
            BaseUrl = BaseUrlBox.Text.Trim(),
            ApiKey = ApiKeyBox.Text.Trim(),
            Model = ModelBox.Text.Trim(),
            Temperature = 0.2,
            SystemPrompt = SystemPromptBox.Text.Trim()
        };

        var dir = Path.GetDirectoryName(savePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(savePath, json, new UTF8Encoding(false));

        SavedFilePath = savePath;
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
