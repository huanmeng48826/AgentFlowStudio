using System.Globalization;
using System.Windows;
using AgentFlowStudio.Core.Models;

namespace AgentFlowStudio.App.Views;

public partial class ApiSettingsWindow : Window
{
    public GlobalApiSettings ResultSettings { get; private set; }

    public ApiSettingsWindow(GlobalApiSettings current)
    {
        InitializeComponent();
        ResultSettings = new GlobalApiSettings
        {
            Provider = current.Provider,
            BaseUrl = current.BaseUrl,
            ApiKey = current.ApiKey,
            Model = current.Model,
            Temperature = current.Temperature,
            TimeoutSeconds = current.TimeoutSeconds
        };

        ProviderCombo.SelectedIndex = (int)ResultSettings.Provider;
        BaseUrlBox.Text = ResultSettings.BaseUrl;
        ApiKeyBox.Text = ResultSettings.ApiKey;
        ModelBox.Text = ResultSettings.Model;
        TempBox.Text = ResultSettings.Temperature.ToString("0.##", CultureInfo.InvariantCulture);
        TimeoutBox.Text = ResultSettings.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
    }

    private void OnPresetOpenAi(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = (int)ApiProvider.OpenAiCompatible;
        BaseUrlBox.Text = "https://api.openai.com/v1";
        ModelBox.Text = "gpt-4o";
    }

    private void OnPresetDeepSeek(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = (int)ApiProvider.OpenAiCompatible;
        BaseUrlBox.Text = "https://api.deepseek.com/v1";
        ModelBox.Text = "deepseek-chat";
    }

    private void OnPresetAnthropic(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = (int)ApiProvider.Anthropic;
        BaseUrlBox.Text = "https://api.anthropic.com";
        ModelBox.Text = "claude-sonnet-4-20250514";
    }

    private void OnPresetGemini(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = (int)ApiProvider.Gemini;
        BaseUrlBox.Text = "https://generativelanguage.googleapis.com";
        ModelBox.Text = "gemini-2.5-pro";
    }

    private void OnPresetQwen(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = (int)ApiProvider.OpenAiCompatible;
        BaseUrlBox.Text = "https://dashscope.aliyuncs.com/compatible-mode/v1";
        ModelBox.Text = "qwen3-coder-plus";
    }

    private void OnPresetKimi(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = (int)ApiProvider.OpenAiCompatible;
        BaseUrlBox.Text = "https://api.moonshot.cn/v1";
        ModelBox.Text = "kimi-k2-0905-preview";
    }

    private void OnPresetZhipu(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = (int)ApiProvider.OpenAiCompatible;
        BaseUrlBox.Text = "https://open.bigmodel.cn/api/paas/v4";
        ModelBox.Text = "glm-4.5";
    }

    private void OnPresetSiliconFlow(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = (int)ApiProvider.OpenAiCompatible;
        BaseUrlBox.Text = "https://api.siliconflow.cn/v1";
        ModelBox.Text = "deepseek-ai/DeepSeek-V3";
    }

    private void OnPresetOpenRouter(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = (int)ApiProvider.OpenAiCompatible;
        BaseUrlBox.Text = "https://openrouter.ai/api/v1";
        ModelBox.Text = "anthropic/claude-sonnet-4";
    }

    private void OnPresetOllama(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = (int)ApiProvider.OpenAiCompatible;
        BaseUrlBox.Text = "http://localhost:11434/v1";
        ModelBox.Text = "qwen2.5-coder:14b";
        ApiKeyBox.Text = "ollama";
    }

    private void OnPresetLmStudio(object sender, RoutedEventArgs e)
    {
        ProviderCombo.SelectedIndex = (int)ApiProvider.OpenAiCompatible;
        BaseUrlBox.Text = "http://localhost:1234/v1";
        ModelBox.Text = "local-model";
        ApiKeyBox.Text = "lm-studio";
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var temp = double.TryParse(TempBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? Math.Clamp(parsed, 0.0, 2.0)
            : 0.2;

        var timeoutSec = int.TryParse(TimeoutBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedTimeout)
            ? (parsedTimeout <= 0 ? 0 : Math.Clamp(parsedTimeout, 10, StepAgentConfig.MaxTimeoutSeconds))
            : 3600;

        ResultSettings = new GlobalApiSettings
        {
            Provider = ProviderCombo.SelectedIndex switch
            {
                1 => ApiProvider.Anthropic,
                2 => ApiProvider.Gemini,
                _ => ApiProvider.OpenAiCompatible
            },
            BaseUrl = BaseUrlBox.Text.Trim(),
            ApiKey = ApiKeyBox.Text.Trim(),
            Model = ModelBox.Text.Trim(),
            Temperature = temp,
            TimeoutSeconds = timeoutSec
        };

        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
