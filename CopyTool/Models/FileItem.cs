using Prism.Mvvm;
using Microsoft.WindowsAPICodePack.Shell;

namespace CopyTool.Models
{
    public enum FileStatus
    {
        Pending,      // 待複製
        Copying,      // 複製中
        Completed,    // 已完成
        Failed        // 失敗
    }

    public class FileItem : BindableBase
    {
        private FileStatus _status = FileStatus.Pending;
        private string _statusText = "待複製";
        private string _statusColor = "#95A5A6";
        private string _errorMessage = string.Empty;

        public string FileName { get; set; } = string.Empty;
        public string RelativePath { get; set; } = string.Empty;
        public string FullPath { get; set; } = string.Empty;
        public long FileSize { get; set; }
        public string FileSizeText { get; set; } = string.Empty;

        // MTP 設備文件的 Shell 解析路徑（字串，無 STA 執行緒限制）
        public string? ShellParsingName { get; set; }
        public string? ParentParsingName { get; set; }

        // 保留相容性（不再使用，勿透過跨執行緒存取）
        public ShellObject? ShellObject { get; set; }
        public ShellObject? ParentShellObject { get; set; }

        public FileStatus Status
        {
            get => _status;
            set
            {
                SetProperty(ref _status, value);
                UpdateStatusDisplay();
            }
        }

        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        public string StatusColor
        {
            get => _statusColor;
            set => SetProperty(ref _statusColor, value);
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            set => SetProperty(ref _errorMessage, value);
        }

        private void UpdateStatusDisplay()
        {
            switch (Status)
            {
                case FileStatus.Pending:
                    StatusText = "⏳ 待複製";
                    StatusColor = "#95A5A6";
                    break;
                case FileStatus.Copying:
                    StatusText = "▶ 複製中";
                    StatusColor = "#3498DB";
                    break;
                case FileStatus.Completed:
                    StatusText = "✓ 已完成";
                    StatusColor = "#27AE60";
                    break;
                case FileStatus.Failed:
                    StatusText = "✗ 失敗";
                    StatusColor = "#E74C3C";
                    break;
            }
        }
    }
}
