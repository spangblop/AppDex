using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private const int FeedbackLimit = 2000;
        // This public submission address grants no access to the private submissions dashboard.
        private static readonly Uri FormspreeEndpoint = new Uri("https://formspree.io/f/xkjbqybq");

        [DataContract]
        private sealed class AnonymousFeedback
        {
            [DataMember(Name = "message")] internal string Message;
            [DataMember(Name = "build", EmitDefaultValue = false)] internal string Build;
        }

        private void OpenFeedbackFromHeader(object sender, RoutedEventArgs e) => OpenAnonymousFeedback(ClosePanel);

        private void OpenAnonymousFeedback(Action back)
        {
            var message = new TextBox { MaxLength = FeedbackLimit, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 145, Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 8, 0, 4) };
            message.SetResourceReference(Control.ForegroundProperty, "AppText");
            message.SetResourceReference(Control.BackgroundProperty, "AppControl");
            message.SetResourceReference(Control.BorderBrushProperty, "AppEdge");
            message.SetResourceReference(TextBox.CaretBrushProperty, "AppText");
            AutomationProperties.SetName(message, "Your feedback");
            var counter = ToolsNote("0 / " + FeedbackLimit);
            counter.HorizontalAlignment = HorizontalAlignment.Right;
            var includeBuild = new CheckBox { Content = "Include build number", IsChecked = true, Margin = new Thickness(0, 5, 0, 12) };
            includeBuild.SetResourceReference(ForegroundProperty, "AppText");
            var cancel = ToolButton("Back", back);
            var send = ToolButton("Send anonymously");
            send.SetResourceReference(BackgroundProperty, "AppAccent");
            send.SetResourceReference(ForegroundProperty, "AppAccentInk");
            send.IsEnabled = false;
            var status = ToolsNote("");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            var fields = new StackPanel { Children = {
                message, counter, includeBuild,
                new WrapPanel { Children = { send, cancel } }, status
            } };
            bool sending = false;
            message.TextChanged += delegate
            {
                counter.Text = message.Text.Length + " / " + FeedbackLimit;
                send.IsEnabled = !sending && !string.IsNullOrWhiteSpace(message.Text);
            };
            send.Click += async delegate
            {
                if (sending || string.IsNullOrWhiteSpace(message.Text)) return;
                sending = true;
                send.IsEnabled = message.IsEnabled = includeBuild.IsEnabled = false;
                status.SetResourceReference(ForegroundProperty, "AppMuted");
                status.Text = "Sending…";
                try
                {
                    var code = await SendAnonymousFeedback(message.Text.Trim(), includeBuild.IsChecked == true);
                    if ((int)code >= 200 && (int)code < 300)
                    {
                        message.Clear();
                        status.SetResourceReference(ForegroundProperty, "AppAccentText");
                        status.Text = "Feedback sent. Thank you!";
                    }
                    else AppError.Write(status, (int)code == 429 ? "Too many submissions. Try again later." :
                        (int)code == 403 || (int)code >= 300 && (int)code < 400 ? "The feedback service requires additional verification." :
                        "Couldn't send feedback (HTTP " + (int)code + "). Please try again.");
                }
                catch (Exception error) when (error is HttpRequestException || error is TaskCanceledException || error is IOException)
                { AppError.Write(status, "Couldn't reach the feedback service. Your message is still here. Try again later."); }
                finally
                {
                    sending = false;
                    message.IsEnabled = includeBuild.IsEnabled = true;
                    send.IsEnabled = !string.IsNullOrWhiteSpace(message.Text);
                }
            };
            ShowPanel("Anonymous feedback", new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, message, centered: true);
        }

        private static async Task<HttpStatusCode> SendAnonymousFeedback(string message, bool includeBuild)
        {
            var feedback = new AnonymousFeedback { Message = message, Build = includeBuild ? AppBuild.VersionNumber : null };
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false })
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 32768 })
            using (var data = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(AnonymousFeedback)).WriteObject(data, feedback);
                using (var request = new HttpRequestMessage(HttpMethod.Post, FormspreeEndpoint))
                {
                    request.Headers.Accept.ParseAdd("application/json");
                    request.Content = new ByteArrayContent(data.ToArray());
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
                    using (var response = await client.SendAsync(request))
                    {
                        if (response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NoContent &&
                            !string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                            return HttpStatusCode.BadRequest;
                        return response.StatusCode;
                    }
                }
            }
        }
    }
}
