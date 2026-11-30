# 自動提交與推送

每次任務完成並通過相關檢查後，若有本次任務的檔案變更，請直接執行以下步驟，無須再次詢問。

1. 用 `git status` 和 `git diff` 核對變更，只暫存本次任務的內容，再用 `git diff --cached` 確認提交範圍。
2. 以簡短訊息說明變更並建立提交，將目前分支推送到 [huang1988pioneer/YoutubeBilibiliSubscription](https://github.com/huang1988pioneer/YoutubeBilibiliSubscription) 的同名分支。
3. 確認推送成功後，在回覆中附上分支名稱與 GitHub 提交連結。

## Windows 版本發佈與桌面更新

每次在 main 完成 APP 功能修改或修正時，一併更新專案的 Version 與 InformationalVersion，預設遞增修訂版號。提交與推送後，在該提交建立並推送對應的 v 版號標籤，讓 GitHub Actions 自動建置並發佈 Windows x64 單一執行檔。

確認 Release 成功後，在本機下載該版本的 Windows 執行檔，核對 GitHub 資產的 SHA-256，並以 YoutubeBilibiliSubscription.exe 檔名更新至 `C:\Users\chbon\OneDrive\Desktop\Vibe Coding`。若桌面 APP 正執行批次操作，先等它完成。若 APP 原本開啟，正常關閉後替換檔案，再從桌面位置重新開啟。完成後附上 Release 連結。
