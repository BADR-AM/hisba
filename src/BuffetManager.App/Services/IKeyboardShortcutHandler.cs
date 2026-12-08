namespace BuffetManager.App.Services;

/// <summary>
/// واجهة موحدة للشاشات لدعم اختصارات لوحة المفاتيح والتركيز التلقائي عند الانتقال بالتنبيهات
/// </summary>
public interface IKeyboardShortcutHandler
{
    void FocusPrimaryInput(string? navigationParameter = null);
    Task ExecuteSaveShortcutAsync();
    void ExecuteCancelOrEscape();
}
