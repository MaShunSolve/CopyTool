using Prism.Commands;
using Prism.Mvvm;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using CopyTool.Models;
using Microsoft.WindowsAPICodePack.Dialogs;
using Microsoft.WindowsAPICodePack.Shell;

namespace CopyTool.ViewModels
{
    public class MainWindowViewModel : BindableBase
    {
        private string _sourceFolder = string.Empty;
        private string _targetFolder = string.Empty;
        private double _progress;
        private string _progressText = "準備就緒";
        private string _logText = string.Empty;
        private bool _isCopying;
        private int _totalFiles;
        private int _completedFiles;
        private int _failedFiles;
        private int _pendingFiles;
        private ShellObject? _sourceShellObject;

        public string SourceFolder { get => _sourceFolder; set => SetProperty(ref _sourceFolder, value); }
        public string TargetFolder { get => _targetFolder; set => SetProperty(ref _targetFolder, value); }
        public double Progress { get => _progress; set => SetProperty(ref _progress, value); }
        public string ProgressText { get => _progressText; set => SetProperty(ref _progressText, value); }
        public string LogText { get => _logText; set => SetProperty(ref _logText, value); }

        public bool IsCopying
        {
            get => _isCopying;
            set { SetProperty(ref _isCopying, value); CopyFilesCommand.RaiseCanExecuteChanged(); }
        }

        public int TotalFiles     { get => _totalFiles;     set => SetProperty(ref _totalFiles, value); }
        public int CompletedFiles { get => _completedFiles; set => SetProperty(ref _completedFiles, value); }
        public int FailedFiles    { get => _failedFiles;    set => SetProperty(ref _failedFiles, value); }
        public int PendingFiles   { get => _pendingFiles;   set => SetProperty(ref _pendingFiles, value); }

        public ObservableCollection<FileItem> FileItems { get; } = new ObservableCollection<FileItem>();

        public DelegateCommand BrowseSourceFolderCommand { get; }
        public DelegateCommand BrowseTargetFolderCommand { get; }
        public DelegateCommand CopyFilesCommand { get; }

        public MainWindowViewModel()
        {
            BrowseSourceFolderCommand = new DelegateCommand(BrowseSourceFolder);
            BrowseTargetFolderCommand = new DelegateCommand(BrowseTargetFolder);
            CopyFilesCommand = new DelegateCommand(ExecuteCopyFiles, CanExecuteCopyFiles);
        }

        // ══════════════════════════════════════════════════════════════════
        // 瀏覽資料夾
        // ══════════════════════════════════════════════════════════════════

        private void BrowseSourceFolder()
        {
            using var dialog = new CommonOpenFileDialog();
            dialog.Title = "請選擇源資料夾 (A)";
            dialog.IsFolderPicker = true;
            dialog.AddToMostRecentlyUsedList = false;
            dialog.AllowNonFileSystemItems = true;
            dialog.EnsureFileExists = true;
            dialog.EnsurePathExists = true;
            dialog.EnsureReadOnly = false;
            dialog.EnsureValidNames = true;
            dialog.Multiselect = false;
            dialog.ShowPlacesList = true;

            if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
            {
                SourceFolder = dialog.FileName;
                try
                {
                    _sourceShellObject?.Dispose();
                    _sourceShellObject = dialog.FileAsShellObject ?? ShellObject.FromParsingName(dialog.FileName);
                    AddLog($"已選擇源資料夾: {_sourceShellObject.Name}");
                    AddLog($"  類型: {(_sourceShellObject.IsFileSystemObject ? "本地文件系統" : "MTP設備")}");
                }
                catch (Exception ex)
                {
                    AddLog($"已選擇源資料夾: {dialog.FileName}");
                    AddLog($"  警告: {ex.Message}");
                }
                CopyFilesCommand.RaiseCanExecuteChanged();
            }
        }

        private void BrowseTargetFolder()
        {
            using var dialog = new CommonOpenFileDialog();
            dialog.Title = "請選擇目標資料夾 (B)";
            dialog.IsFolderPicker = true;
            dialog.AddToMostRecentlyUsedList = false;
            dialog.AllowNonFileSystemItems = false;
            dialog.EnsureFileExists = false;
            dialog.EnsurePathExists = false;
            dialog.Multiselect = false;

            if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
            {
                TargetFolder = dialog.FileName;
                AddLog($"已選擇目標資料夾: {TargetFolder}");
                CopyFilesCommand.RaiseCanExecuteChanged();
            }
        }

        private bool CanExecuteCopyFiles() =>
            !string.IsNullOrEmpty(SourceFolder) && !string.IsNullOrEmpty(TargetFolder) && !IsCopying;

        // ══════════════════════════════════════════════════════════════════
        // 主流程
        // ══════════════════════════════════════════════════════════════════

        private async void ExecuteCopyFiles()
        {
            if (!Directory.Exists(TargetFolder))
            {
                try { Directory.CreateDirectory(TargetFolder); }
                catch (Exception ex)
                {
                    System.Windows.MessageBox.Show($"無法創建目標資料夾: {ex.Message}", "錯誤",
                        System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                    return;
                }
            }

            IsCopying = true;
            Progress = 0;
            ProgressText = "準備中...";
            LogText = string.Empty;
            FileItems.Clear();
            TotalFiles = CompletedFiles = FailedFiles = PendingFiles = 0;

            try { File.WriteAllText(_logFilePath, $"=== CopyTool Debug Log {DateTime.Now} ===\r\n"); } catch { }

            AddLog("開始複製操作...");
            AddLog($"源: {SourceFolder}");
            AddLog($"目標: {TargetFolder}");
            AddLog("========================================");

            try
            {
                if (Directory.Exists(SourceFolder))
                {
                    // ── 本地文件系統：掃描 → 複製 ──
                    ProgressText = "正在掃描本地文件...";
                    await RunOnStaThread(() => ScanLocalFiles(SourceFolder));
                    TotalFiles = FileItems.Count;
                    PendingFiles = TotalFiles;
                    AddLog($"掃描完成：共 {TotalFiles} 個文件");
                    AddLog("開始複製...");
                    await RunOnStaThread(() => CopyLocalFilesSequentially());
                }
                else if (_sourceShellObject != null)
                {
                    // ── MTP 裝置：單次遍歷（掃描+複製同步，利用存活的 ShellObject）──
                    ProgressText = "正在連接 MTP 裝置...";
                    AddLog("MTP 模式：掃描與複製同步進行（IShellItem BindToHandler(BHID_Stream)）");
                    await RunOnStaThread(() => ScanAndCopyMtp(_sourceShellObject!, "", TargetFolder));
                }
                else
                {
                    throw new InvalidOperationException("無法存取源資料夾，請重新點擊「瀏覽」選擇");
                }

                Progress = 100;
                ProgressText = $"完成！成功: {CompletedFiles}，失敗: {FailedFiles}";
                AddLog("========================================");
                AddLog($"✓ 成功: {CompletedFiles} 個");
                if (FailedFiles > 0) AddLog($"✗ 失敗: {FailedFiles} 個");

                string failDetails = "";
                if (FailedFiles > 0)
                {
                    var failedItems = FileItems.Where(f => f.Status == FileStatus.Failed).Take(5).ToList();
                    failDetails = "\n\n─── 失敗原因 ───\n" +
                        string.Join("\n", failedItems.Select(f => $"• {f.FileName}\n  {f.ErrorMessage}"));
                    if (FailedFiles > 5) failDetails += $"\n... 及其他 {FailedFiles - 5} 個";
                    failDetails += $"\n\n詳細 log：{_logFilePath}";
                }

                System.Windows.MessageBox.Show(
                    $"文件複製完成！\n\n成功: {CompletedFiles} 個\n失敗: {FailedFiles} 個{failDetails}",
                    "完成",
                    System.Windows.MessageBoxButton.OK,
                    FailedFiles > 0 ? System.Windows.MessageBoxImage.Warning : System.Windows.MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                AddLog($"錯誤: {ex.Message}");
                System.Windows.MessageBox.Show($"複製過程中發生錯誤: {ex.Message}", "錯誤",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
            finally
            {
                IsCopying = false;
            }
        }

        // ══════════════════════════════════════════════════════════════════
        // 本地文件系統：掃描 + 複製
        // ══════════════════════════════════════════════════════════════════

        private record LocalEntry(string RelativePath, string FileName, string FullPath, long FileSize);

        private void ScanLocalFiles(string sourceDir)
        {
            var all = GetLocalFiles(sourceDir, sourceDir);
            var batch = new List<FileItem>();
            int count = 0;

            foreach (var e in all)
            {
                try
                {
                    batch.Add(new FileItem
                    {
                        FileName     = e.FileName,
                        RelativePath = e.RelativePath,
                        FullPath     = e.FullPath,
                        FileSize     = e.FileSize,
                        FileSizeText = FormatFileSize(e.FileSize),
                        Status       = FileStatus.Pending,
                    });
                    count++;

                    if (count % 50 == 0)
                    {
                        var b = new List<FileItem>(batch);
                        System.Windows.Application.Current.Dispatcher.Invoke(() =>
                        {
                            foreach (var fi in b) FileItems.Add(fi);
                            ProgressText = $"掃描中... 已找到 {count} 個";
                        });
                        batch.Clear();
                    }
                }
                catch (Exception ex)
                {
                    AddLog($"掃描跳過 {e.RelativePath}: {ex.Message}");
                }
            }

            if (batch.Count > 0)
            {
                var b = new List<FileItem>(batch);
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    foreach (var fi in b) FileItems.Add(fi);
                });
            }
        }

        private List<LocalEntry> GetLocalFiles(string dir, string baseDir)
        {
            var files = new List<LocalEntry>();
            try
            {
                foreach (var f in Directory.GetFiles(dir))
                {
                    long size = 0;
                    try { size = new FileInfo(f).Length; } catch { }
                    files.Add(new LocalEntry(Path.GetRelativePath(baseDir, f), Path.GetFileName(f), f, size));
                }
                foreach (var sub in Directory.GetDirectories(dir))
                    files.AddRange(GetLocalFiles(sub, baseDir));
            }
            catch (Exception ex) { AddLog($"讀取目錄失敗 {dir}: {ex.Message}"); }
            return files;
        }

        private void CopyLocalFilesSequentially()
        {
            int index = 0;
            foreach (var fileItem in FileItems)
            {
                index++;
                try
                {
                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        fileItem.Status = FileStatus.Copying;
                        ProgressText = $"複製 ({index}/{TotalFiles}): {fileItem.FileName}";
                        Progress = (double)index / TotalFiles * 100;
                    });

                    string targetFile = Path.Combine(TargetFolder, fileItem.RelativePath);
                    string? targetDir = Path.GetDirectoryName(targetFile);
                    if (!string.IsNullOrEmpty(targetDir)) Directory.CreateDirectory(targetDir);

                    CopyLocalFile(fileItem.FullPath, targetFile);

                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        fileItem.Status = FileStatus.Completed;
                        CompletedFiles++;
                        PendingFiles--;
                    });
                    AddLog($"✓ {fileItem.RelativePath}");
                }
                catch (Exception ex)
                {
                    AddLog($"✗ {fileItem.RelativePath}: {ex.Message}");
                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        fileItem.Status = FileStatus.Failed;
                        fileItem.ErrorMessage = ex.Message;
                        FailedFiles++;
                        PendingFiles--;
                    });
                }
            }
        }

        private static void CopyLocalFile(string src, string dst)
        {
            const int bufSize = 1024 * 1024;
            using var srcStream = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, bufSize);
            using var dstStream = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, bufSize);
            var buffer = new byte[bufSize];
            int read;
            while ((read = srcStream.Read(buffer, 0, buffer.Length)) > 0)
                dstStream.Write(buffer, 0, read);

            try
            {
                File.SetCreationTime(dst, File.GetCreationTime(src));
                File.SetLastWriteTime(dst, File.GetLastWriteTime(src));
            }
            catch { }
        }

        // ══════════════════════════════════════════════════════════════════
        // MTP 裝置：單次遍歷（掃描+複製同步）
        // ══════════════════════════════════════════════════════════════════

        // IShellItem COM 介面（GUID: 43826D1E-E718-42EE-BC55-A1E261C37BFE）
        [ComImport]
        [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetParent(out IShellItem ppsi);
            [PreserveSig] int GetDisplayName(int sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
        }

        // BHID_Stream GUID：取得檔案內容的 IStream 處理器
        private static readonly Guid _bhidStream    = new("1CEBB3AB-7C10-499A-A417-92CA16C4CB83");
        private static readonly Guid _iidIStream     = new("0000000C-0000-0000-C000-000000000046");
        private static readonly Guid _iidIShellItem  = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

        /// <summary>
        /// 遞迴掃描 MTP 資料夾，每發現一個檔案立即複製。
        /// 關鍵：item 在 foreach 迴圈體（包含整個遞迴呼叫）期間保持存活，
        ///       foreach 要到此次迴圈體完全返回後才會呼叫 MoveNext()（進而 Dispose 上一個 item）。
        /// </summary>
        private void ScanAndCopyMtp(ShellObject shellFolder, string relPath, string targetBase)
        {
            if (shellFolder is not ShellContainer container) return;

            AddLog($"進入: {(string.IsNullOrEmpty(relPath) ? "(根目錄)" : relPath)}");
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
                ProgressText = $"掃描中: {(string.IsNullOrEmpty(relPath) ? "(根目錄)" : relPath)}");

            foreach (ShellObject item in container)
            {
                try
                {
                    string itemName = "";
                    try { itemName = item.Name ?? ""; } catch { }

                    bool isDir = item is ShellContainer;

                    if (isDir)
                    {
                        string newRel    = string.IsNullOrEmpty(relPath) ? itemName : Path.Combine(relPath, itemName);
                        string newTarget = Path.Combine(targetBase, itemName);
                        try { Directory.CreateDirectory(newTarget); } catch { }

                        // item 作為參數傳入遞迴，整個遞迴完成前 item 保持存活
                        ScanAndCopyMtp(item, newRel, newTarget);
                    }
                    else
                    {
                        // 趁 item 仍存活提取大小
                        long fileSize = 0;
                        try
                        {
                            var sz = item.Properties.System.Size;
                            if (sz?.Value.HasValue == true) fileSize = (long)sz.Value.Value;
                        }
                        catch { }

                        string fileRelPath = string.IsNullOrEmpty(relPath) ? itemName : Path.Combine(relPath, itemName);
                        string targetFile  = Path.Combine(targetBase, itemName);

                        var fileItem = new FileItem
                        {
                            FileName     = itemName,
                            RelativePath = fileRelPath,
                            FullPath     = "",
                            FileSize     = fileSize,
                            FileSizeText = FormatFileSize(fileSize),
                            Status       = FileStatus.Copying,
                        };

                        System.Windows.Application.Current.Dispatcher.Invoke(() =>
                        {
                            FileItems.Add(fileItem);
                            TotalFiles++;
                            ProgressText = $"複製中 ({TotalFiles}): {itemName} ({fileItem.FileSizeText})";
                        });
                        AddLog($"[{TotalFiles}] {fileRelPath} ({FormatFileSize(fileSize)})");

                        // 趁 item 仍存活，立即透過 IStream 複製
                        try
                        {
                            CopyMtpItemViaStream(item, targetFile);

                            System.Windows.Application.Current.Dispatcher.Invoke(() =>
                            {
                                fileItem.Status = FileStatus.Completed;
                                CompletedFiles++;
                                if (TotalFiles > 0)
                                    Progress = (double)(CompletedFiles + FailedFiles) / TotalFiles * 100;
                            });
                            AddLog($"  ✓ 完成");
                        }
                        catch (Exception copyEx)
                        {
                            AddLog($"  ✗ 失敗 [{copyEx.GetType().Name}]: {copyEx}");
                            System.Windows.Application.Current.Dispatcher.Invoke(() =>
                            {
                                fileItem.Status       = FileStatus.Failed;
                                fileItem.ErrorMessage = copyEx.Message;
                                FailedFiles++;
                                if (TotalFiles > 0)
                                    Progress = (double)(CompletedFiles + FailedFiles) / TotalFiles * 100;
                            });
                        }
                    }
                }
                catch (Exception itemEx)
                {
                    AddLog($"項目處理失敗: {itemEx.Message}");
                }
            }
        }

        /// <summary>
        /// 透過 IShellItem.BindToHandler(BHID_Stream) 從存活的 ShellObject 讀取 IStream 並寫入本地檔案。
        /// 避免了所有「從 ParsingName 字串重建 ShellItem」的問題（iPhone MTP GUID 無法重建）。
        /// </summary>
        private void CopyMtpItemViaStream(ShellObject liveItem, string targetFile)
        {
            // Step 1: 透過反射取得 WindowsAPICodePack 內部的 NativeShellItem（IShellItem2 COM 物件）
            var nativeProp = typeof(ShellObject).GetProperty("NativeShellItem",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

            if (nativeProp == null)
                throw new InvalidOperationException("反射找不到 NativeShellItem 屬性（WindowsAPICodePack 版本不符）");

            object? nativeObj = nativeProp.GetValue(liveItem);
            if (nativeObj == null)
                throw new InvalidOperationException("NativeShellItem 為 null");

            // Step 2: 取得 IUnknown 指標，然後 QueryInterface → IShellItem
            IntPtr pUnk = Marshal.GetIUnknownForObject(nativeObj);
            try
            {
                Guid iidShellItem = _iidIShellItem;
                int hrQI = Marshal.QueryInterface(pUnk, ref iidShellItem, out IntPtr pShellItem);
                if (hrQI != 0 || pShellItem == IntPtr.Zero)
                    throw new InvalidOperationException($"QueryInterface(IShellItem) 失敗: hr=0x{hrQI:X8}");

                try
                {
                    IShellItem shellItem = (IShellItem)Marshal.GetObjectForIUnknown(pShellItem);

                    // Step 3: BindToHandler(BHID_Stream) 取得檔案內容的 IStream
                    Guid bhid      = _bhidStream;
                    Guid iidStream = _iidIStream;
                    int hr = shellItem.BindToHandler(IntPtr.Zero, ref bhid, ref iidStream, out IntPtr pStream);

                    if (hr != 0 || pStream == IntPtr.Zero)
                        throw new InvalidOperationException($"BindToHandler(BHID_Stream) 失敗: hr=0x{hr:X8}");

                    var comStream = (System.Runtime.InteropServices.ComTypes.IStream)Marshal.GetObjectForIUnknown(pStream);
                    Marshal.Release(pStream); // GetObjectForIUnknown 已 AddRef，釋放我們自己的 ref

                    try
                    {
                        // Step 4: 從 IStream 讀取並寫入本地檔案
                        using var fs = new FileStream(targetFile, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024);
                        var buffer = new byte[256 * 1024];
                        IntPtr pBytesRead = Marshal.AllocHGlobal(sizeof(int));
                        try
                        {
                            while (true)
                            {
                                comStream.Read(buffer, buffer.Length, pBytesRead);
                                int bytesRead = Marshal.ReadInt32(pBytesRead);
                                if (bytesRead <= 0) break;
                                fs.Write(buffer, 0, bytesRead);
                            }
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(pBytesRead);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(comStream);
                    }
                }
                finally
                {
                    Marshal.Release(pShellItem);
                }
            }
            finally
            {
                Marshal.Release(pUnk);
            }
        }

        // ══════════════════════════════════════════════════════════════════
        // 工具方法
        // ══════════════════════════════════════════════════════════════════

        private string FormatFileSize(long bytes)
        {
            string[] sizes = { "B", "KB", "MB", "GB", "TB" };
            double len = bytes;
            int order = 0;
            while (len >= 1024 && order < sizes.Length - 1) { order++; len /= 1024; }
            return $"{len:0.##} {sizes[order]}";
        }

        private static readonly string _logFilePath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "CopyToolDebug.txt");

        private void AddLog(string message)
        {
            string logMessage = $"[{DateTime.Now:HH:mm:ss}] {message}";
            LogText += logMessage + "\n";
            Console.WriteLine(logMessage);
            try { File.AppendAllText(_logFilePath, logMessage + "\r\n"); } catch { }
        }

        private static Task RunOnStaThread(Action action)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try { action(); tcs.SetResult(true); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            return tcs.Task;
        }
    }
}
