# Task board with Microsoft To Do

Use **Task board** to see tasks from your Microsoft To Do lists in one place. This source is read-only.
Existing boards keep using [Trello](TRELLO.md).

## Connect on the computer

1. In [Microsoft Entra](https://entra.microsoft.com/), choose **App registrations › New registration**.
   Register a desktop app for accounts in any organizational directory and personal Microsoft accounts.
   If your organization limits registrations or device sign-in, ask your administrator.
2. In **Authentication**, enable **Allow public client flows** and save. The
   [device code flow](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-device-code)
   needs no redirect URI or client secret.
3. In **API permissions**, select **Microsoft Graph › Delegated permissions › Tasks.Read**.
   Copy the **Application (client) ID** from Overview.
4. In PhoneBox desktop **Settings › General › Microsoft To Do**, enter the client ID and click **Connect**.
   Leave Settings open. Follow the Microsoft link, enter the code shown by your own Settings page and approve
   read access. Wait for **Connected**. If the code expires, click **Connect** again.
5. Add **Web & data › Task board** to a page, select **Microsoft To Do** as the task source, choose a view
   and save. Use an updated panel app or the browser panel.

## Views

- **All tasks** shows open tasks across lists, earliest due first, then tasks without dates.
- **Due today** uses the computer’s calendar date. Microsoft To Do’s manual My Day selection is unavailable.
- **Important** shows open tasks marked with a star.
- **Planned** shows open tasks with due dates, including overdue tasks.
- **Completed** shows finished tasks, most recently completed first.

Each board shows up to 200 matching tasks. The Trello rule, board filter and card-opening option apply only to Trello.

## Privacy and disconnecting

The agent requests delegated `Tasks.Read` and `offline_access` to refresh its sign-in. It reads Microsoft Graph
on demand when a Microsoft board is visible. Boards share one reading for five minutes. The phone receives
only the task title, list name, due date, importance and completion state. Task notes and tokens stay off the panel.

Switch the source or remove the board to stop its requests. **Disconnect** in desktop Settings removes the
saved sign-in and clears cached data for all boards on this computer. A panel already showing tasks updates
on its next check. Disconnecting from PhoneBox leaves the Microsoft app registration in place.
