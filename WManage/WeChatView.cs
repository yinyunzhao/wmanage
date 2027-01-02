namespace WManage;

public sealed record WeChatView(string Hint, List<AccessibleNode> Chats, List<AccessibleNode> Members)
{
    public List<AccessibleNode> ChatLists { get; } = [];
    public List<AccessibleNode> MemberLists { get; } = [];
    // Only inspect rows inside a labelled list. Chat text and search boxes can
    // contain the same words as a list heading.
    public static WeChatView Inspect(TreeSnapshot snapshot)
    {
        var root = snapshot.Roots.FirstOrDefault();
        if (root?.ClassName is "mmui::LoginWindow")
            return new("这是微信登录页。登录后请重新扫描并选择主窗口。", [], []);
        if (root == null || root.Children.Count == 0)
            return new("未读取到窗口内的条目，请切换到微信主窗口后刷新。", [], []);

        var chats = new List<AccessibleNode>();
        var members = new List<AccessibleNode>();
        var result = new WeChatView("", chats, members);
        foreach (var list in AutomationService.Flatten(snapshot.Roots))
        {
            if (list.Role is not ("ControlType.List" or "ControlType.DataGrid" or "ControlType.Tree")) continue;
            var title = list.Name.Trim();
            var isMembers = title is "群成员" or "群聊成员" or "群成员列表" or "Group Members"
                || list.AutomationId is "group_member_list" or "chat_member_list";
            var isChats = title is "会话" or "会话列表" or "聊天" or "聊天列表" or "Chats"
                || list.AutomationId is "session_list" or "chat_list";
            if (isMembers == isChats) continue;
            (isMembers ? result.MemberLists : result.ChatLists).Add(list);
            foreach (var item in Rows(list))
            {
                if (string.IsNullOrWhiteSpace(item.Name)) continue;
                if (isMembers && item.Name.Trim() is "添加" or "移出" or "移除" or "查看更多" or "查看全部群成员" or "添加群成员" or "删除群成员") continue;
                (isMembers ? members : chats).Add(item);
            }
        }
        var hint = (chats.Count, members.Count) switch
        {
            (0, 0) when root.ClassName == "mmui::XDialog" => "当前为微信弹窗，请选择主窗口或打开群成员列表。",
            (0, 0) => "未识别到列表。请展开群成员后刷新，也可在“控件树”中查看。",
            (_, 0) => "打开目标会话，在微信中展开群成员后刷新。",
            _ => "仅显示当前可读取的成员条目。请核对后加入名单。"
        };
        return result with { Hint = hint };
    }

    private static IEnumerable<AccessibleNode> Rows(AccessibleNode parent)
    {
        foreach (var item in parent.Children)
        {
            if (item.Role is "ControlType.ListItem" or "ControlType.DataItem" or "ControlType.TreeItem")
                yield return item;
            else if (item.Role is "ControlType.Group" or "ControlType.Pane" or "ControlType.Custom")
                foreach (var row in Rows(item)) yield return row;
        }
    }
}
