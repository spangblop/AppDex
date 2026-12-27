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
using System.Windows.Threading;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private const int FeedbackLimit = 2000;
        private ScrollViewer feedbackPanel;
        private TextBox feedbackFocus;
        private Action feedbackBack;
        private bool feedbackSending;
        private Func<string, bool, Task<HttpStatusCode>> removalFeedbackSender = SendFeedback;
        private bool feedbackDraftDirty;
        private FeedbackDraft feedbackDraft;
        private readonly DispatcherTimer feedbackDraftSave = new DispatcherTimer(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(600) };
        internal bool HasFeedbackSubmission => feedbackSending;
        private string FeedbackDraftFile => Path.Combine(Path.GetDirectoryName(catalog.PreferencesFile), "feedback-draft.json");
        // This public submission address grants no access to the private submissions dashboard.
        private static readonly Uri FormspreeEndpoint = new Uri("https://formspree.io/f/xkjbqybq");

        [DataContract]
        private sealed class FeedbackSubmission
        {
            [DataMember(Name = "message")] internal string Message;
            [DataMember(Name = "build", EmitDefaultValue = false)] internal string Build;
        }

        [DataContract]
        private sealed class FeedbackDraft
        {
            [DataMember(EmitDefaultValue = false)] internal string Message;
            [DataMember(EmitDefaultValue = false)] internal bool? IncludeBuild;
        }

        private void OpenFeedbackFromHeader(object sender, RoutedEventArgs e) => OpenFeedback(ClosePanel);

        private void ShowRemovalFeedback(bool deleteData)
        {
            var reason = new TextBox { MaxLength = FeedbackLimit - 32, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 100, Padding = new Thickness(9, 7, 9, 7),
                Margin = new Thickness(0, 0, 0, 9) };
            reason.SetResourceReference(Control.ForegroundProperty, "AppText");
            reason.SetResourceReference(Control.BackgroundProperty, "AppControl");
            reason.SetResourceReference(Control.BorderBrushProperty, "AppEdge");
            reason.SetResourceReference(TextBox.CaretBrushProperty, "AppText");
            AutomationProperties.SetName(reason, "Optional reason for deleting AppDex");
            var nah = SmallButton("Nah");
            nah.Margin = new Thickness(0, 0, 7, 0);
            var submit = SmallButton("Submit");
            submit.SetResourceReference(BackgroundProperty, "AppAccent");
            submit.SetResourceReference(ForegroundProperty, "AppAccentInk");
            submit.IsEnabled = false;
            var status = ToolsNote("");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            var panel = new StackPanel { MaxWidth = 470, Children = { reason,
                ToolsNote("Optional. Submit sends your reason and AppDex build number to the developer."),
                new WrapPanel { Children = { nah, submit } }, status } };
            bool sent = false;
            void ContinueRemoval()
            {
                if (!panelOpen || !ReferenceEquals(DrawerContent.Content, panel)) return;
                if (HasBackupOperation || HasFeedbackSubmission) { status.Text = "Wait for the current operation to finish."; return; }
                if (QuitRequested == null) { AppError.Write(status, "The application host is unavailable."); return; }
                nah.IsEnabled = submit.IsEnabled = false;
                try
                {
                    if (deleteData) AppDataReset.StageRemoval(ProfileFolder);
                    else AppDataReset.StageApplicationRemoval(ProfileFolder);
                    QuitRequested.Invoke();
                }
                catch (Exception error)
                {
                    AppError.Write(status, "Couldn't prepare removal. " + error.Message);
                    nah.IsEnabled = true;
                    submit.IsEnabled = !sent && !string.IsNullOrWhiteSpace(reason.Text);
                }
            }
            reason.TextChanged += delegate { submit.IsEnabled = !feedbackSending && !sent && !string.IsNullOrWhiteSpace(reason.Text); };
            nah.Click += delegate { ContinueRemoval(); };
            submit.Click += async delegate
            {
                if (feedbackSending || sent || string.IsNullOrWhiteSpace(reason.Text)) return;
                feedbackSending = true;
                reason.IsEnabled = nah.IsEnabled = submit.IsEnabled = false;
                status.SetResourceReference(ForegroundProperty, "AppMuted");
                status.Text = "Sending feedback…";
                try
                {
                    var code = await removalFeedbackSender("Removal feedback\n" + reason.Text.Trim(), true);
                    sent = (int)code >= 200 && (int)code < 300;
                    if (!sent) AppError.Write(status, "Couldn't send feedback. Try again or choose Nah to continue.");
                }
                catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException || error is IOException)
                {
                    AppError.Write(status, "Couldn't reach the feedback service. Try again or choose Nah to continue.");
                }
                finally
                {
                    feedbackSending = false;
                    reason.IsEnabled = nah.IsEnabled = true;
                    submit.IsEnabled = !sent && !string.IsNullOrWhiteSpace(reason.Text);
                }
                if (sent) ContinueRemoval();
            };
            ShowPanel("Any specific reason for deleting?", panel, reason, centered: true);
            Drawer.Width = Math.Min(Drawer.Width, 510);
        }

        private void OpenFeedback(Action back)
        {
            feedbackBack = back;
            if (feedbackPanel != null)
            {
                ShowPanel("Feedback / Message me", feedbackPanel, feedbackFocus, centered: true);
                return;
            }
            feedbackDraft = ReadFeedbackDraft();
            feedbackDraftSave.Tick += delegate { SaveFeedbackDraft(); };
            var message = new TextBox { MaxLength = FeedbackLimit, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 145, Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 8, 0, 4), Text = feedbackDraft.Message ?? "" };
            message.SetResourceReference(Control.ForegroundProperty, "AppText");
            message.SetResourceReference(Control.BackgroundProperty, "AppControl");
            message.SetResourceReference(Control.BorderBrushProperty, "AppEdge");
            message.SetResourceReference(TextBox.CaretBrushProperty, "AppText");
            var messageLabel = new TextBlock { Text = "Message" };
            AutomationProperties.SetLabeledBy(message, messageLabel);
            var counter = ToolsNote(message.Text.Length + " / " + FeedbackLimit);
            counter.HorizontalAlignment = HorizontalAlignment.Right;
            var emailNote = ToolsNote("(Chances of me seeing your feedback are high. It sends me an email.)");
            emailNote.FontSize = 12;
            emailNote.Margin = new Thickness(0, 4, 12, 8);
            var messageDetails = new DockPanel();
            DockPanel.SetDock(counter, Dock.Right);
            messageDetails.Children.Add(counter);
            messageDetails.Children.Add(emailNote);
            var includeBuild = new CheckBox { Content = "Include build number", IsChecked = feedbackDraft.IncludeBuild ?? true,
                Margin = new Thickness(0, 5, 0, 12) };
            includeBuild.SetResourceReference(ForegroundProperty, "AppText");
            var cancel = ToolButton("Back", () => feedbackBack?.Invoke());
            var send = ToolButton("Send anonymously");
            send.SetResourceReference(BackgroundProperty, "AppAccent");
            send.SetResourceReference(ForegroundProperty, "AppAccentInk");
            send.IsEnabled = !string.IsNullOrWhiteSpace(message.Text);
            var status = ToolsNote("");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            var fields = new StackPanel { Children = {
                messageLabel, message, messageDetails, includeBuild,
                new WrapPanel { Children = { send, cancel } }, status
            } };
            message.TextChanged += delegate
            {
                counter.Text = message.Text.Length + " / " + FeedbackLimit;
                send.IsEnabled = !feedbackSending && !string.IsNullOrWhiteSpace(message.Text);
                feedbackDraft.Message = message.Text.Length == 0 ? null : message.Text;
                QueueFeedbackDraft();
            };
            includeBuild.Click += delegate { feedbackDraft.IncludeBuild = includeBuild.IsChecked == true; QueueFeedbackDraft(); };
            send.Click += async delegate
            {
                if (feedbackSending || string.IsNullOrWhiteSpace(message.Text)) return;
                feedbackSending = true;
                send.IsEnabled = message.IsEnabled = includeBuild.IsEnabled = false;
                status.SetResourceReference(ForegroundProperty, "AppMuted");
                status.Text = "Sending…";
                try
                {
                    var code = await SendFeedback(message.Text.Trim(), includeBuild.IsChecked == true);
                    if ((int)code >= 200 && (int)code < 300)
                    {
                        message.Clear();
                        SaveFeedbackDraft();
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
                    feedbackSending = false;
                    message.IsEnabled = includeBuild.IsEnabled = true;
                    send.IsEnabled = !string.IsNullOrWhiteSpace(message.Text);
                }
            };
            feedbackPanel = new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            feedbackFocus = message;
            ShowPanel("Feedback / Message me", feedbackPanel, feedbackFocus, centered: true);
        }

        private void QueueFeedbackDraft()
        {
            feedbackDraftDirty = true;
            feedbackDraftSave.Stop();
            feedbackDraftSave.Start();
        }

        private FeedbackDraft ReadFeedbackDraft()
        {
            try
            {
                using (var input = File.OpenRead(FeedbackDraftFile))
                    return (FeedbackDraft)new DataContractJsonSerializer(typeof(FeedbackDraft)).ReadObject(input) ?? new FeedbackDraft();
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is SerializationException || error is System.Xml.XmlException)
            { return new FeedbackDraft(); }
        }

        private void SaveFeedbackDraft()
        {
            feedbackDraftSave.Stop();
            if (!feedbackDraftDirty) return;
            string path = FeedbackDraftFile;
            string staging = path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var output = File.Create(staging))
                    new DataContractJsonSerializer(typeof(FeedbackDraft)).WriteObject(output, feedbackDraft);
                if (File.Exists(path)) File.Replace(staging, path, null);
                else File.Move(staging, path);
                feedbackDraftDirty = false;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is SerializationException)
            { AnnounceError("Couldn't save your feedback draft. " + error.Message); }
        }

        private static async Task<HttpStatusCode> SendFeedback(string message, bool includeBuild)
        {
            var feedback = new FeedbackSubmission { Message = message, Build = includeBuild ? AppBuild.VersionNumber : null };
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false })
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 32768 })
            using (var data = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(FeedbackSubmission)).WriteObject(data, feedback);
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
