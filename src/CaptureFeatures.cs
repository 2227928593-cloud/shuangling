using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;

internal sealed partial class ShuanglingDesktop
{
    private const int CaptureHotkeyId = 0x5354;
    private const uint ModAlt = 0x0001;
    private const uint VkS = 0x53;

    private readonly string captureHotkeyOffFile = Path.Combine(
        RuntimePaths.Current.DataDirectory, "desktop-pet.capture-hotkey-off");
    private readonly List<PinImageWindow> pinWindows = new List<PinImageWindow>();
    internal ILocalImageOcr imageOcr = new HybridLocalImageOcr();

    private CheckBox captureHotkeyOption;
    private MenuItem closeAllPinsMenu;
    private bool captureHotkeyEnabled = true;
    private bool captureHotkeyRegistered;
    private bool captureHookAdded;
    private bool captureOverlayOpen;

    private void InitializeCaptureFeatures()
    {
        captureHotkeyEnabled = !File.Exists(captureHotkeyOffFile);
    }

    private void RegisterCaptureHotkey(HwndSource source)
    {
        if (source == null || handle == IntPtr.Zero) return;
        if (!captureHookAdded)
        {
            source.AddHook(HandleCaptureHotkey);
            captureHookAdded = true;
        }
        if (!captureHotkeyEnabled || captureHotkeyRegistered) return;
        captureHotkeyRegistered = RegisterHotKey(handle, CaptureHotkeyId, ModAlt, VkS);
    }

    private void UnregisterCaptureHotkey()
    {
        if (!captureHotkeyRegistered || handle == IntPtr.Zero) return;
        UnregisterHotKey(handle, CaptureHotkeyId);
        captureHotkeyRegistered = false;
    }

    private void SetCaptureHotkeyEnabled(bool enabled)
    {
        captureHotkeyEnabled = enabled;
        SaveToggle(captureHotkeyOffFile, !enabled);
        if (captureHotkeyOption != null) captureHotkeyOption.IsChecked = enabled;
        if (handle == IntPtr.Zero) return;

        if (enabled)
        {
            RegisterCaptureHotkey(PresentationSource.FromVisual(this) as HwndSource);
            if (!captureHotkeyRegistered)
                Say("快捷键 Alt+S 已被其他程序占用，可在右键菜单使用截图贴图。", Inspect, false);
        }
        else
        {
            UnregisterCaptureHotkey();
        }
    }

    private IntPtr HandleCaptureHotkey(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == CaptureHotkeyId)
        {
            handled = true;
            if (captureHotkeyEnabled) StartScreenCapture();
        }
        return IntPtr.Zero;
    }

    private void StartScreenCapture()
    {
        if (captureOverlayOpen) return;
        captureOverlayOpen = true;
        try
        {
            Rectangle bounds;
            var screen = ScreenCapture.CaptureVirtualScreen(out bounds);
            var overlay = new ScreenCaptureOverlay(screen, bounds, delegate(CaptureAction action, Bitmap crop, System.Windows.Point? location) {
                captureOverlayOpen = false;
                if (crop == null) return;
                try
                {
                    if (action == CaptureAction.Pin)
                    {
                        ShowPinWindow(crop, location);
                    }
                    else if (action == CaptureAction.CopyText)
                    {
                        var ignored = CopyCapturedTextAsync(crop);
                    }
                    else if (action == CaptureAction.CopyImage)
                    {
                        if (ScreenCapture.CopyBitmapToClipboard(crop))
                            Say("截图已复制到剪贴板。", Inspect, false);
                        else
                            Say("剪贴板被占用，请重试。", Inspect, false);
                    }
                    else if (action == CaptureAction.SavePng)
                    {
                        SaveCapturedPng(crop);
                    }
                }
                finally
                {
                    crop.Dispose();
                }
            });
            overlay.Show();
        }
        catch (Exception)
        {
            captureOverlayOpen = false;
            Say("无法捕获屏幕画面，请重试。", Inspect, false);
        }
    }

    private void PinClipboardImage()
    {
        var bmp = ScreenCapture.ReadClipboardBitmap();
        if (bmp == null)
        {
            Say("剪贴板里当前没有图片。", Inspect, false);
            return;
        }
        try
        {
            ShowPinWindow(bmp, null);
        }
        finally
        {
            bmp.Dispose();
        }
    }

    internal PinImageWindow ShowPinWindow(Bitmap bitmap, System.Windows.Point? locationDip)
    {
        var pin = new PinImageWindow(
            bitmap,
            locationDip,
            imageOcr,
            CloseAllPinWindows,
            delegate(string text) { ReceivePinTextToChat(text); },
            delegate(string text) { ReceivePinTextToTodo(text); });
        pinWindows.Add(pin);
        pin.Closed += delegate { pinWindows.Remove(pin); };
        pin.Show();
        return pin;
    }

    internal bool ReceivePinTextToChat(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        Navigate(Page.Chat);
        if (chatInput == null) return false;
        int limit = chatInput.MaxLength > 0 ? chatInput.MaxLength : 1000;
        chatInput.Text = LocalImageOcr.FormatForChatDraft(chatInput.Text, text, limit);
        chatInput.CaretIndex = chatInput.Text.Length;
        SocialStatus("已从贴图填入聊天框，确认后点击「发送」。");
        return true;
    }

    internal bool ReceivePinTextToTodo(string text)
    {
        string title = LocalImageOcr.FormatForTodoTitle(text, TodoTool.TitleLimit);
        if (title.Length == 0) return false;
        Navigate(Page.Chat);
        RequestTodo(title, null, false);
        return true;
    }

    internal void CloseAllPinWindows()
    {
        foreach (var pin in pinWindows.ToArray())
        {
            try { pin.Close(); }
            catch (Exception) { }
        }
        pinWindows.Clear();
    }

    internal async Task<bool> CopyCapturedTextAsync(Bitmap sourceBitmap)
    {
        if (sourceBitmap == null || sourceBitmap.Width <= 0 || sourceBitmap.Height <= 0)
        {
            Say("截图为空，无法识别文字。", Inspect, false);
            return false;
        }
        var owned = new Bitmap(sourceBitmap);
        try
        {
            var ocrTask = imageOcr.RecognizeAsync(owned);
            if (!ocrTask.IsCompleted)
            {
                Say("正在识别截图文字…", Inspect, false);
            }
            var result = await ocrTask;
            if (result != null && !string.IsNullOrEmpty(result.ErrorMessage))
            {
                Say(result.ErrorMessage, Inspect, false);
                return false;
            }
            string text = result == null ? "" : LocalImageOcr.JoinAll(result.Words);
            if (string.IsNullOrWhiteSpace(text))
            {
                Say("未识别到可复制的文字。", Inspect, false);
                return false;
            }
            if (ScreenCapture.CopyTextToClipboard(text))
            {
                Say("已复制全部 " + text.Length + " 字到剪贴板。", Inspect, false);
                return true;
            }
            Say("剪贴板被占用，请重试。", Inspect, false);
            return false;
        }
        catch (Exception)
        {
            Say("本地文字识别失败，请重试。", Inspect, false);
            return false;
        }
        finally
        {
            owned.Dispose();
        }
    }

    private void SaveCapturedPng(Bitmap bitmap)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存截图为 PNG",
            Filter = "PNG 图片 (*.png)|*.png",
            FileName = "霜铃截图-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png"
        };
        if (dialog.ShowDialog() == true)
        {
            try
            {
                bitmap.Save(dialog.FileName, ImageFormat.Png);
                Say("截图已保存。", Inspect, false);
            }
            catch (Exception)
            {
                Say("截图保存失败，请检查目录权限。", Inspect, false);
            }
        }
    }
}
