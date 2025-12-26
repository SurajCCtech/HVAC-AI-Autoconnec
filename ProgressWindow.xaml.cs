using System.Windows;

namespace HVACAutoConnect
{
    // Simple WPF window used to display progress and streaming responses from OpenAI.
    // Provides thread-safe methods to update UI text and progress state from background tasks.
    public partial class ProgressWindow : Window
    {
        public ProgressWindow()
        {
            InitializeComponent();

            // Initialize with starting message
            StatusText.Text = "Starting AI analysis...";
            ResponseText.Text = "Initializing OpenAI connection...\n\n";
        }

        // Update the status label text (thread-safe)
        public void UpdateStatus(string status)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => UpdateStatus(status));
                return;
            }

            StatusText.Text = status;
            System.Diagnostics.Debug.WriteLine($"[Status] {status}");
        }

        // Append incremental text to the response text area (thread-safe)
        public void AppendResponse(string text)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => AppendResponse(text));
                return;
            }

            ResponseText.Text += text;
            ScrollViewer.ScrollToEnd();
            System.Diagnostics.Debug.WriteLine($"[Response] {text}");
        }

        // Mark the operation complete and enable the Close button. Provides a final status message.
        public void SetComplete(bool success, string finalMessage = "")
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => SetComplete(success, finalMessage));
                return;
            }

            ProgressBar.IsIndeterminate = false;
            ProgressBar.Value = 100;
            CloseButton.IsEnabled = true;

            if (!string.IsNullOrEmpty(finalMessage))
            {
                StatusText.Text = finalMessage;
            }
            else
            {
                StatusText.Text = success ? "Analysis complete!" : "Analysis failed";
            }

            System.Diagnostics.Debug.WriteLine($"[Complete] Success={success}, Message={finalMessage}");
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }
    }
}
