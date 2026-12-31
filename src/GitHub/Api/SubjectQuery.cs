using System.Text;
using System.Text.Json;

namespace DeskNotifier.Plugins.GitHub.Api;

/// <summary>
/// 查 issue 和 PR 最近發生什麼事的 GraphQL。收件匣只說「哪一個有新動靜」，不說誰做了什麼。
/// 只用很早就有的欄位，舊的 GitHub Enterprise Server 才看得懂。
/// </summary>
internal static class SubjectQuery
{
    private static readonly string Fragments = $$"""
        fragment Subject on IssueOrPullRequest {
          __typename
          ... on Issue {
            id title body createdAt author { login }
            timelineItems(last: {{Limits.EventsPerThread}}, itemTypes: [ISSUE_COMMENT, ASSIGNED_EVENT, CLOSED_EVENT, REOPENED_EVENT]) {
              nodes { __typename ...Commented ...Assigned ...Closed ...Reopened }
            }
          }
          ... on PullRequest {
            id title body createdAt author { login }
            timelineItems(last: {{Limits.EventsPerThread}}, itemTypes: [ISSUE_COMMENT, PULL_REQUEST_REVIEW, REVIEW_REQUESTED_EVENT, ASSIGNED_EVENT, MERGED_EVENT, CLOSED_EVENT, REOPENED_EVENT, PULL_REQUEST_COMMIT]) {
              nodes { __typename ...Commented ...Reviewed ...Asked ...Assigned ...Merged ...Closed ...Reopened ...Pushed }
            }
          }
        }
        fragment Commented on IssueComment { id url createdAt body author { login } }
        fragment Reviewed on PullRequestReview { id url submittedAt state body author { login } comments(first: 1) { nodes { id body } } }
        fragment Asked on ReviewRequestedEvent { id createdAt actor { login } requestedReviewer { __typename ... on User { login } ... on Team { name } } }
        fragment Assigned on AssignedEvent { id createdAt actor { login } assignee { __typename ... on User { login } } }
        fragment Merged on MergedEvent { id createdAt actor { login } }
        fragment Closed on ClosedEvent { id createdAt actor { login } }
        fragment Reopened on ReopenedEvent { id createdAt actor { login } }
        fragment Pushed on PullRequestCommit { id commit { messageHeadline committedDate author { name user { login } } } }
        """;

    /// <summary>一次查好幾個。擁有者、repo 和編號用變數傳，不接進查詢文字。</summary>
    public static string Build(IReadOnlyList<GitHubThread> threads)
    {
        var (parameters, body, variables) = (new List<string>(), new StringBuilder(), new Dictionary<string, object>());
        for (var i = 0; i < threads.Count; i++)
        {
            parameters.Add($"$o{i}: String!, $r{i}: String!, $n{i}: Int!");
            body.Append($"  t{i}: repository(owner: $o{i}, name: $r{i}) {{ issueOrPullRequest(number: $n{i}) {{ ...Subject }} }}\n");
            (variables[$"o{i}"], variables[$"r{i}"], variables[$"n{i}"]) = (threads[i].Owner, threads[i].Repo, threads[i].Number);
        }

        return JsonSerializer.Serialize(new { query = $"query({string.Join(", ", parameters)}) {{\n{body}}}\n{Fragments}", variables });
    }

    /// <returns>key 是 <see cref="GitHubThread.Id"/>。沒有權限看的不在裡面。</returns>
    public static IEnumerable<KeyValuePair<string, Subject>> Read(JsonElement reply, IReadOnlyList<GitHubThread> threads)
    {
        for (var i = 0; i < threads.Count; i++)
        {
            if (reply.Child("data").Child($"t{i}").Child("issueOrPullRequest") is not { ValueKind: JsonValueKind.Object } json) continue;
            yield return new(threads[i].Id, new Subject(
                json.Text("title"), json.Text("body"), json.Child("author").Text("login"), json.Time("createdAt") ?? default,
                [.. json.Child("timelineItems").List("nodes").Select(ReadEvent).OfType<TimelineEvent>().OrderBy(e => e.At)]) { Id = json.Text("id") });
        }
    }

    private static TimelineEvent? ReadEvent(JsonElement json)
    {
        var (id, at, actor) = (json.Text("id"), json.Time("createdAt") ?? json.Time("submittedAt") ?? default, json.Child("actor").Text("login"));
        var (body, address, author) = (json.Text("body"), json.Text("url"), json.Child("author").Text("login"));
        switch (json.Text("__typename"))
        {
            case "IssueComment":
                return new TimelineEvent(id, EventKind.Comment, author, at, body, address, "", false) { BodyId = id };
            case "PullRequestReview":
                var kind = json.Text("state") switch
                {
                    "APPROVED" => EventKind.Approve,
                    "CHANGES_REQUESTED" => EventKind.RequestChanges,
                    _ => EventKind.Review,
                };

                // 只在程式碼旁邊留言的 review，本身沒有內容，拿第一則留言
                var (textId, text) = body.Length > 0 ? (id, body) : json.Child("comments").List("nodes").Select(c => (c.Text("id"), c.Text("body"))).FirstOrDefault(("", ""));
                return new TimelineEvent(id, kind, author, at, text, address, "", false) { BodyId = textId };
            case "ReviewRequestedEvent":
                var reviewer = json.Child("requestedReviewer");
                var isTeam = reviewer.Text("__typename") == "Team";
                return new TimelineEvent(id, EventKind.AskReview, actor, at, "", "", isTeam ? reviewer.Text("name") : reviewer.Text("login"), isTeam);
            case "AssignedEvent":
                return new TimelineEvent(id, EventKind.Assign, actor, at, "", "", json.Child("assignee").Text("login"), false);
            case "MergedEvent":
                return new TimelineEvent(id, EventKind.Merge, actor, at, "", "", "", false);
            case "ClosedEvent":
                return new TimelineEvent(id, EventKind.Close, actor, at, "", "", "", false);
            case "ReopenedEvent":
                return new TimelineEvent(id, EventKind.Reopen, actor, at, "", "", "", false);
            case "PullRequestCommit":
                var commit = json.Child("commit");
                var pusher = commit.Child("author");
                return new TimelineEvent(
                    id, EventKind.Commit, pusher.Child("user").Text("login") is { Length: > 0 } login ? login : pusher.Text("name"), commit.Time("committedDate") ?? default,
                    commit.Text("messageHeadline"), "", "", false);
            default:
                return null;
        }
    }
}
