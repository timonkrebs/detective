using System.Collections.Concurrent;
using System.Text;
using Detective.Core;
using Detective.Core.Model;

namespace Detective.Tests;

public class TrendAnalysisTests
{
    [Fact]
    public void Shows_how_a_file_became_more_complex()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/One.cs", Code(complexity: 3));
        repo.Commit("Add rules");
        repo.Write("A/One.cs", Code(complexity: 8));
        repo.Commit("Add more, \"quoted\" ones");

        var result = Trends(repo);

        var trend = result.Files[0];
        Assert.Equal(("A/One.cs", 7), (trend.FileName, trend.Rise));
        Assert.Equal((new FileState(1, 1), new FileState(8, 11)), (trend.Start, trend.Now));
        Assert.Equal(
            new[] { (1, "init", 1, 0, 1, 0), (2, "Add rules", 6, 1, 3, 2), (3, "Add more, \"quoted\" ones", 5, 0, 8, 5) },
            trend.Changes.Select(change =>
                (change.Number, change.Message, change.LinesAdded, change.LinesRemoved, change.State.Complexity, change.Rise)));
        var latest = trend.Changes[^1];
        Assert.Equal((repo.Git("rev-parse", "HEAD").Trim(), "Test User"), (latest.Commit, latest.Author));
        Assert.Equal((3, null, trend.Changes[0].Date), (result.Commits, result.StartCommit, result.Start));
    }

    [Fact]
    public void The_largest_rise_comes_first()
    {
        using var repo = new TempGitRepo();
        repo.Write("Large.cs", Code(20));
        repo.Write("Grows.cs", Code(2));
        repo.Write("GrowsToo.cs", Code(12));
        repo.Write("Shrinks.cs", Code(9));
        repo.Write("Unchanged.cs", Code(5));
        repo.Commit("init");
        repo.Write("Large.cs", Code(21));
        repo.Write("Grows.cs", Code(6));
        repo.Write("GrowsToo.cs", Code(16));
        repo.Write("Shrinks.cs", Code(4));
        repo.Commit("change");

        var files = Trends(repo, new Limits { LimitCommits = 1 }).Files;

        Assert.Equal(
            new[] { ("GrowsToo.cs", 4), ("Grows.cs", 4), ("Large.cs", 1), ("Shrinks.cs", -5) },
            files.Select(file => (file.FileName, file.Rise)));
    }

    [Fact]
    public void A_file_starts_with_what_it_was_like_before_the_latest_commits()
    {
        using var repo = new TempGitRepo();
        repo.Write("Old.cs", Code(4));
        repo.Commit("init");
        var before = repo.Git("rev-parse", "HEAD").Trim();
        repo.Write("Old.cs", Code(6));
        repo.Write("New.cs", Code(10));
        repo.Commit("Add a file");
        repo.Write("New.cs", Code(11));
        repo.Commit("change");

        var result = Trends(repo, new Limits { LimitCommits = 2 });

        Assert.Equal((2, before), (result.Commits, result.StartCommit));
        // A new file did not grow by being added.
        Assert.Equal(
            new[] { ("Old.cs", 4, 6, 1), ("New.cs", 10, 11, 2) },
            result.Files.Select(file => (file.FileName, file.Start.Complexity, file.Now.Complexity, file.Changes.Count)));
        Assert.Equal(new[] { null, (DateTimeOffset?)result.Files[1].Changes[0].Date }, result.Files.Select(file => file.Added));
        Assert.Equal(new[] { 0, 1 }, result.Files[1].Changes.Select(change => change.Rise));

        // Nor is it new only because the history begins.
        Assert.Equal(new[] { true, false }, Trends(repo).Files.Select(file => file.Added == null));
    }

    [Fact]
    public void The_history_of_a_shallow_clone_does_not_begin_with_a_change()
    {
        using var repo = new TempGitRepo();
        repo.Write("Old.cs", Code(4));
        repo.Commit("init\n\nThis is the\nparent of all commits.");
        repo.Write("Other.txt", "");
        repo.Commit("not about the old file");
        repo.Write("Old.cs", Code(6));
        repo.Write("New.cs", Code(2));
        repo.Commit("change");
        using var clone = new TempGitRepo();
        clone.Git("fetch", "-q", "--depth", "2", new Uri(repo.Path).AbsoluteUri, "HEAD:shallow");
        clone.Git("checkout", "-q", "shallow");

        foreach (var limits in new[] { null, new Limits { LimitCommits = 0 }, new Limits { LimitCommits = 2 }, new Limits { LimitMonths = 1 } })
        {
            var result = Trends(clone, limits);
            Assert.Equal((1, repo.Git("rev-parse", "HEAD~1").Trim(), true), (result.Commits, result.StartCommit, result.IsHistoryIncomplete));
            Assert.Equal(new[] { ("Old.cs", 2, false, 1), ("New.cs", 0, true, 1) },
                result.Files.Select(file => (file.FileName, file.Rise, file.Added != null, file.Changes.Count)));
            Assert.StartsWith("1 commit on the main line since ", result.DescribePeriod());
            Assert.EndsWith("; this shallow clone has no older ones", result.DescribePeriod());
        }

        // Nothing is missing if fewer commits are of interest, or if there are no older ones.
        foreach (var limits in new[] { new Limits { LimitCommits = 1 }, new Limits { LimitCommits = 0 } })
        {
            Assert.False(Trends(clone, limits).IsHistoryIncomplete);
            clone.Git("fetch", "-q", "--depth", "3", new Uri(repo.Path).AbsoluteUri, "HEAD");
        }
        Assert.Equal((3, false), (Trends(clone).Commits, Trends(clone).IsHistoryIncomplete));
    }

    [Fact]
    public void A_clone_with_a_single_commit_knows_no_changes()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/One.cs", Code(6));
        repo.Commit("change");
        using var clone = new TempGitRepo();
        clone.Git("fetch", "-q", "--depth", "1", new Uri(repo.Path).AbsoluteUri, "HEAD:shallow");
        clone.Git("checkout", "-q", "shallow");

        var result = Trends(clone);

        Assert.Equal((0, true, 0), (result.Commits, result.IsHistoryIncomplete, result.Files.Count));
        Assert.StartsWith("0 commits on the main line since ", result.DescribePeriod());
        Assert.Equal(new[] { 6, 1 }, Engine(clone).TrendsOfAllFiles().Files.Select(file => file.Now.Complexity));
    }

    [Fact]
    public void Without_limits_the_last_hundred_commits_count()
    {
        using var repo = new TempGitRepo();
        repo.Write("A.cs", Code(1));
        repo.Commit("init");
        repo.Write("A.cs", Code(3));
        repo.Commit("change");
        for (var i = 0; i < 99; i++) repo.Git("commit", "-q", "--allow-empty", "-m", "empty");

        Assert.Equal((100, 2), (Trends(repo).Commits, Trends(repo).Files.Single().Rise));

        repo.Git("commit", "-q", "--allow-empty", "-m", "empty");
        Assert.Equal((100, 0), (Trends(repo).Commits, Trends(repo).Files.Count));
        foreach (var limits in new[] { new Limits { LimitCommits = 0 }, new Limits { LimitCommits = 500 }, new Limits { LimitMonths = 1 } })
            Assert.Equal((102, 2), (Trends(repo, limits).Commits, Trends(repo, limits).Files.Single().Rise));
    }

    [Fact]
    public void A_merged_branch_is_one_change()
    {
        using var repo = new TempGitRepo();
        repo.Write("A.cs", Code(2));
        repo.Commit("init");
        repo.Git("checkout", "-q", "-b", "feature");
        repo.Write("A.cs", Code(3));
        repo.Commit("feature: first part");
        repo.Write("A.cs", Code(7));
        repo.Commit("feature: second part");
        repo.Git("checkout", "-q", "-");
        repo.Write("A.cs", "// Another change that takes place at the same time.\n" + Code(2));
        repo.Commit("comment");
        repo.Git("merge", "-q", "--no-ff", "-m", "Merge branch 'feature'", "feature");

        var trend = Assert.Single(Trends(repo).Files);

        Assert.Equal(
            new[] { ("init", 2, 5), ("comment", 2, 6), ("feature: second part; feature: first part", 7, 11) },
            trend.Changes.Select(change => (change.Message, change.State.Complexity, change.State.Lines)));
        Assert.Equal((5, 0), (trend.Changes[^1].LinesAdded, trend.Changes[^1].LinesRemoved));
    }

    [Fact]
    public void A_merge_is_explained_by_the_pull_request_and_its_authors()
    {
        using var repo = new TempGitRepo();
        repo.Write("A.cs", Code(2));
        repo.Write("B.cs", Code(2));
        repo.Commit("init");
        repo.Git("checkout", "-q", "-b", "feature");
        CommitAs("Ann", "A.cs", 3, "wip");
        CommitAs("Bob", "B.cs", 3, "typo");
        CommitAs("Cem", "A.cs", 5, "review");
        CommitAs("Ann", "A.cs", 6, "review again");
        repo.Git("checkout", "-q", "-");
        repo.Git("config", "user.name", "Maintainer");
        repo.Git("merge", "-q", "--no-ff", "--no-commit", "feature");
        repo.Write("C.cs", Code(2)); // not even part of the branch
        repo.Git("add", "-A");
        repo.Git("commit", "-q", "-m", "Merge pull request #7 from ann/feature", "-m", "Add rules, finally\n\nMore about it");

        Assert.Equal(
            new[] { ("Ann, Cem", "Add rules, finally"), ("Bob", "Add rules, finally"), ("Maintainer", "Add rules, finally") },
            LatestChanges(repo));

        void CommitAs(string author, string file, int complexity, string message)
        {
            repo.Git("config", "user.name", author);
            repo.Write(file, Code(complexity));
            repo.Commit(message);
        }
    }

    [Theory]
    [InlineData("Merge branch 'feature' into main", "Title\n\nSee merge request !1", "Title")] // GitLab
    [InlineData("Merged in feature (pull request #1)", "Title\n\n* 3\n\nApproved-by: Ann", "Title")] // Bitbucket
    [InlineData("Merge pull request 'Title' (#1) from ann/feature into main", "Reviewed-on: https://example.com/1", "Title")] // Gitea
    [InlineData("Merged PR 1: Title", "About it", "Merged PR 1: Title")] // Azure DevOps
    [InlineData("Title (#1)", "About it", "Title (#1)")] // one of the choices on GitHub
    [InlineData("Merge two classes (#1)", "About it", "Merge two classes (#1)")]
    [InlineData("Merge pull request #1 from ann/feature", "#2 Title", "#2 Title")] // begins with an issue
    [InlineData("Merge pull request #1 from ann/feature", "#nullable enable", "#nullable enable")]
    [InlineData("Merge pull request #1 from ann/feature", "* Use A instead of B", "* Use A instead of B")]
    [InlineData("Merge branch 'feature'", "", "4; 3; 2 and 1 more")]
    [InlineData("Merge branch 'feature'", "# Conflicts:\n#\tA.cs", "4; 3; 2 and 1 more")]
    [InlineData("Merge branch 'feature'", "Conflicts:\n\tA.cs", "4; 3; 2 and 1 more")] // old versions of Git
    [InlineData("Merge branch 'feature'", "## Changes\n\nAbout them", "4; 3; 2 and 1 more")]
    [InlineData("Merge branch 'feature'", "Signed-off-by: Ann <ann@example.com>", "4; 3; 2 and 1 more")]
    [InlineData("Merge branch 'feature'", "Co-Authored-By: Ann <ann@example.com>", "4; 3; 2 and 1 more")]
    [InlineData("Merge branch 'feature'", "Reviewed-on: https://example.com/1", "4; 3; 2 and 1 more")]
    [InlineData("Merge branch 'feature'", "Change-Id: I0c2f9c3f", "4; 3; 2 and 1 more")] // Gerrit
    [InlineData("Merge branch 'feature'", "* feature:\n  4\n  3", "4; 3; 2 and 1 more")] // git merge --log
    [InlineData("Merge branch 'feature'", "* feature: (4 commits)\n  4\n  ...", "4; 3; 2 and 1 more")] // git merge --log=1
    public void A_merge_is_explained_by_its_title_or_else_by_its_commits(string subject, string body, string expected)
    {
        using var repo = new TempGitRepo();
        repo.Write("Old.cs", Code(10));
        repo.Commit("init");
        repo.Git("checkout", "-q", "-b", "feature");
        repo.Git("mv", "Old.cs", "Between.cs"); // the main line never sees this name
        repo.Commit("1");
        repo.Git("mv", "Between.cs", "New.cs");
        repo.Commit("2");
        repo.Git("checkout", "-q", "-b", "part"); // merged into the branch, not into the main line
        repo.Write("New.cs", Code(12));
        repo.Commit("3");
        repo.Git("checkout", "-q", "feature");
        repo.Git("merge", "-q", "--no-ff", "-m", "Merge branch 'part' into feature", "part");
        repo.Write("New.cs", Code(13));
        repo.Commit("4");
        repo.Write("Other.txt", "");
        repo.Commit("another file");
        repo.Git("checkout", "-q", "-B", "main", "HEAD~5");
        repo.Git("merge", "-q", "--no-ff", "--cleanup=whitespace", "-m", subject, "-m", body, "feature");

        Assert.Equal(new[] { ("Test User", expected) }, LatestChanges(repo));
    }

    [Fact]
    public void A_branch_may_not_know_that_a_file_was_moved_in_the_meantime()
    {
        using var repo = new TempGitRepo();
        repo.Write("Old/A.cs", Code(8));
        repo.Commit("init");
        repo.Git("checkout", "-q", "-b", "feature");
        repo.Git("config", "user.name", "Ann");
        repo.Write("Old/A.cs", Code(9));
        repo.Commit("change the file");
        repo.Git("checkout", "-q", "-");
        repo.Git("config", "user.name", "Maintainer");
        repo.Git("mv", "Old", "New");
        repo.Commit("move the folder");
        repo.Git("merge", "-q", "--no-ff", "-m", "Merge branch 'feature'", "feature");

        Assert.Equal(new[] { ("Ann", "change the file") }, LatestChanges(repo));
    }

    [Fact]
    public void A_former_name_does_not_count_if_the_branch_knows_the_new_one()
    {
        using var repo = new TempGitRepo();
        repo.Write("Old.cs", Code(8));
        repo.Commit("init");
        repo.Git("mv", "Old.cs", "New.cs");
        repo.Commit("rename");
        repo.Write("Old.cs", Code(1));
        repo.Commit("another file takes over the name");
        repo.Git("checkout", "-q", "-b", "feature");
        repo.Write("Old.cs", Code(2));
        repo.Commit("change the other file");
        repo.Write("New.cs", Code(9));
        repo.Commit("change the renamed file");
        repo.Git("checkout", "-q", "-");
        repo.Git("merge", "-q", "--no-ff", "-m", "Merge branch 'feature'", "feature");

        Assert.Equal(new[] { ("Test User", "change the renamed file"), ("Test User", "change the other file") }, LatestChanges(repo));
    }

    /// <summary>To Git, the last commit that is known adds all files, no matter what it was about.</summary>
    [Fact]
    public void A_shallow_clone_does_not_know_what_happened_at_the_beginning_of_a_branch()
    {
        using var repo = new TempGitRepo();
        repo.Write("A.cs", Code(2));
        repo.Write("D.cs", Code(2));
        repo.Commit("init");
        repo.Git("checkout", "-q", "-b", "feature");
        foreach (var (author, file) in new[] { ("Ann", "A.cs"), ("Bob", "B.cs"), ("Cem", "C.cs") })
        {
            repo.Git("config", "user.name", author);
            repo.Write(file, Code(3));
            repo.Commit($"change {file}");
        }
        repo.Git("checkout", "-q", "-");
        repo.Git("config", "user.name", "Maintainer");
        repo.Git("mv", "A.cs", "A2.cs");
        repo.Write("E.cs", Code(2));
        repo.Commit("change what the branch does not know");
        repo.Git("merge", "-q", "--no-ff", "--no-commit", "feature");
        repo.Write("D.cs", Code(3)); // the branch did not change these two
        repo.Write("E.cs", Code(3));
        repo.Commit("Merge branch 'feature'");
        using var clone = new TempGitRepo();
        clone.Git("fetch", "-q", "--depth", "3", new Uri(repo.Path).AbsoluteUri, "HEAD");
        clone.Git("reset", "-q", "--hard", "FETCH_HEAD");

        var byMerge = new[] { ("Maintainer", "Merge branch 'feature'"), ("Maintainer", "Merge branch 'feature'") };
        Assert.Equal([("Ann", "change A.cs"), ("Bob", "change B.cs"), ("Cem", "change C.cs"), .. byMerge], LatestChanges(repo));
        Assert.Equal([("Bob", "Merge branch 'feature'"), ("Bob", "Merge branch 'feature'"), ("Cem", "change C.cs"), .. byMerge], LatestChanges(clone));
    }

    /// <summary>Its first commit adds all files, too, but this time they are really new.</summary>
    [Fact]
    public void Another_project_can_be_merged()
    {
        using var other = new TempGitRepo();
        other.Git("config", "user.name", "Ann");
        other.Write("B.cs", Code(3));
        other.Commit("begin the other project");
        using var repo = new TempGitRepo();
        repo.Write("A.cs", Code(2));
        repo.Commit("init");
        repo.Git("fetch", "-q", other.Path, "HEAD");
        repo.Git("merge", "-q", "--allow-unrelated-histories", "-m", "Merge the other project", "FETCH_HEAD");

        Assert.Equal(new[] { ("Test User", "init"), ("Ann", "begin the other project") }, LatestChanges(repo));
    }

    [Fact]
    public void Each_merge_of_a_branch_is_explained_by_its_own_commits()
    {
        var start = DateTimeOffset.Now.AddDays(-9);
        using var repo = new TempGitRepo();
        repo.Write("A.cs", Code(2));
        repo.Commit("init", start);
        repo.Git("branch", "-M", "main");
        repo.Git("branch", "part");
        repo.Git("checkout", "-q", "-b", "feature");
        repo.Write("A.cs", Code(3));
        repo.Commit("1", start.AddDays(1));
        MergeFeature();
        repo.Git("checkout", "-q", "part");
        repo.Write("A.cs", "// Another change that takes place at the same time.\n" + Code(2));
        repo.Commit("2", start.AddDays(2));
        repo.Git("checkout", "-q", "feature");
        repo.Write("A.cs", Code(4));
        repo.Commit("3", start.AddDays(3));
        repo.Git("merge", "-q", "-m", "Merge branch 'part' into feature", "part");
        MergeFeature();

        Assert.Equal(new[] { "init", "1", "3; 2" }, Assert.Single(Trends(repo).Files).Changes.Select(change => change.Message));

        void MergeFeature()
        {
            repo.Git("checkout", "-q", "main");
            repo.Git("merge", "-q", "--no-ff", "-m", "Merge branch 'feature'", "feature");
        }
    }

    [Fact]
    public void A_merge_does_not_bring_what_was_there_before()
    {
        using var repo = new TempGitRepo();
        repo.Write("A.cs", Code(2));
        repo.Commit("init");
        repo.Write("A.cs", Code(3));
        repo.Commit("before the branch");
        repo.Git("checkout", "-q", "-b", "feature");
        repo.Write("A.cs", Code(4));
        repo.Commit("on the branch");
        repo.Git("checkout", "-q", "-");
        repo.Write("Other.txt", "");
        repo.Commit("on the main line");
        repo.Git("merge", "-q", "--no-ff", "-m", "Merge branch 'feature'", "feature");

        var trend = Assert.Single(Trends(repo, new Limits { LimitCommits = 1 }).Files);

        Assert.Equal(("on the branch", 1), (Assert.Single(trend.Changes).Message, trend.Rise));
    }

    [Fact]
    public void Commits_of_the_main_line_are_not_blamed_on_a_later_merge()
    {
        using var repo = new TempGitRepo();
        repo.Write("A.cs", Code(2));
        repo.Commit("init");
        repo.Git("branch", "feature");
        repo.Write("A.cs", Code(3));
        repo.Commit("on the main line");
        repo.Git("checkout", "-q", "feature");
        repo.Write("B.cs", Code(2));
        repo.Commit("on the branch");
        repo.Git("merge", "-q", "-m", "Merge branch 'main' into feature", "@{-1}");
        Assert.Equal(new[] { ("Test User", "on the main line"), ("Test User", "on the branch") }, LatestChanges(repo));

        repo.Write("A.cs", Code(4));
        repo.Commit("again on the branch");
        repo.Git("checkout", "-q", "@{-1}");
        repo.Git("merge", "-q", "--no-ff", "--no-commit", "feature");
        repo.Write("C.cs", Code(2));
        repo.Commit("Merge branch 'feature'");
        Assert.Equal(
            new[] { ("Test User", "again on the branch"), ("Test User", "on the branch"), ("Test User", "Merge branch 'feature'") },
            LatestChanges(repo));
    }

    [Fact]
    public void Renamed_files_keep_their_history()
    {
        using var repo = new TempGitRepo();
        repo.Write("Old.cs", Code(10));
        repo.Write("Removed.cs", Code(30));
        repo.Commit("init");
        repo.Git("rm", "-q", "Removed.cs");
        repo.Commit("remove");
        repo.Git("mv", "Old.cs", "Removed.cs"); // takes over the name of another file
        repo.Write("Removed.cs", Code(12));
        repo.Commit("rename");
        repo.Write("Old.cs", "class Another { }"); // and its own name is free for a new one
        repo.Commit("new file");

        var files = Trends(repo).Files;

        Assert.Equal(new[] { 10, 12 }, files.Single(file => file.FileName == "Removed.cs").Changes.Select(change => change.State.Complexity));
        Assert.Equal(new[] { 1 }, files.Single(file => file.FileName == "Old.cs").Changes.Select(change => change.State.Complexity));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_new_file_does_not_inherit_the_history_of_its_name(bool renamedOneIsDeleted)
    {
        using var repo = new TempGitRepo();
        repo.Write("Rules.cs", Code(10));
        repo.Commit("init");
        repo.Git("mv", "Rules.cs", "OldRules.cs");
        repo.Commit("make room");
        if (renamedOneIsDeleted)
        {
            repo.Git("rm", "-q", "OldRules.cs");
            repo.Commit("delete");
        }
        repo.Write("Rules.cs", "// These are new.\nclass Rules { }");
        repo.Commit("new rules");

        var trend = Trends(repo).Files.Single(file => file.FileName == "Rules.cs");

        Assert.Equal(("new rules", 0), (Assert.Single(trend.Changes).Message, trend.Rise));
        Assert.NotNull(trend.Added);
    }

    [Fact]
    public void Only_the_files_of_the_latest_commit_count()
    {
        using var repo = new TempGitRepo();
        repo.Write("Deleted.cs", Code(5));
        repo.Write("Restored.cs", Code(6));
        repo.Commit("init");
        repo.Git("rm", "-q", "Deleted.cs", "Restored.cs");
        repo.Commit("delete");
        repo.Write("Restored.cs", Code(7));
        repo.Commit("restore");
        repo.Write("NotCommitted.cs", Code(8));

        var trend = Assert.Single(Trends(repo).Files);

        Assert.Equal(("Restored.cs", 1), (trend.FileName, trend.Rise));
        Assert.Equal(new[] { ("init", 0), ("restore", 1) }, trend.Changes.Select(change => (change.Message, change.Rise)));
    }

    [Fact]
    public void Nothing_changes_without_a_reason_even_if_a_filter_leaves_out_the_commit()
    {
        using var repo = new TempGitRepo();
        foreach (var (message, complexity) in new[] { ("init", 2), ("chore: format", 5), ("Add rules", 6) })
        {
            repo.Write("A.cs", Code(complexity));
            repo.Commit(message);
        }
        Configure(repo, """{ "filter": { "files": ["**/*.cs"], "logs": ["chore:"] } }""");

        Assert.Equal(
            new[] { ("init", 0), ("chore: format", 3), ("Add rules", 1) },
            Assert.Single(Trends(repo).Files).Changes.Select(change => (change.Message, change.Rise)));
    }

    [Theory]
    [InlineData("", "Api/Db/Order.cs Api/Order.cs Web/Page.cs")]
    [InlineData("Api", "Api/Order.cs")]
    [InlineData("Api/", "Api/Order.cs")]
    [InlineData("Api/Db", "Api/Db/Order.cs")]
    public void A_module_can_be_selected(string module, string files)
    {
        using var repo = new TempGitRepo();
        foreach (var file in new[] { "Api/Order.cs", "Api/Db/Order.cs", "Web/Page.cs", "Tools/Tool.cs", "Web/page.css" }) repo.Write(file, Code(2));
        repo.Commit("init");
        Configure(repo, """{ "scopes": ["Api", "Api/Db", "Web"], "filter": { "files": ["**/*.cs"] } }""");

        Assert.Equal(files.Split(' '), Engine(repo).Trends(module).Files.Select(file => file.FileName).Order(StringComparer.Ordinal));
        Assert.Equal(4, Engine(repo).TrendsOfAllFiles().Files.Count);
    }

    [Fact]
    public void All_files_include_those_that_did_not_change()
    {
        using var repo = new TempGitRepo();
        repo.Write("Changed.cs", Code(3));
        repo.Write("Unchanged.cs", Code(4));
        repo.Commit("init");
        repo.Write("Changed.cs", Code(5));
        repo.Commit("change");

        var files = Engine(repo).TrendsOfAllFiles(new Limits { LimitCommits = 1 }).Files;

        Assert.Equal(new[] { ("Changed.cs", 3, 5, 1), ("Unchanged.cs", 4, 4, 0) },
            files.Select(file => (file.FileName, file.Start.Complexity, file.Now.Complexity, file.Changes.Count)));
    }

    /// <summary>Both measure the same file, once in the history and once in the working tree.</summary>
    [Fact]
    public void The_present_is_what_the_hotspots_show()
    {
        using var repo = new TempGitRepo();
        repo.Write("One.cs", Code(4));
        repo.Write("app/größe {1}.ts", "export const size = (a: number) => a > 1 ? a : 1;\r\n// the end");
        File.WriteAllText(Path.Combine(repo.Path, "Utf16.cs"), Code(3), Encoding.Unicode);
        repo.Write("page.html", "<p>\n</p>");
        repo.Commit("init");
        Configure(repo, """{ "scopes": ["."], "filter": { "files": ["**/*.{cs,ts,html}"] } }""");

        var trends = Trends(repo).Files.OrderBy(file => file.FileName, StringComparer.Ordinal).ToList();

        Assert.Equal(new[] { "One.cs", "Utf16.cs", "app/größe {1}.ts", "page.html" }, trends.Select(file => file.FileName));
        Assert.Equal(Hotspots(ComplexityMetric.McCabe), trends.Select(file => file.Now.Complexity));
        Assert.Equal(Hotspots(ComplexityMetric.Length), trends.Select(file => file.Now.Lines));

        IEnumerable<int> Hotspots(ComplexityMetric metric) => Engine(repo).Hotspots(new HotspotCriteria { Metric = metric }).Hotspots
            .OrderBy(file => file.FileName, StringComparer.Ordinal).Select(file => file.Complexity);
    }

    [Fact]
    public void The_same_content_can_mean_something_else_in_another_language()
    {
        const string loop = "class C { void M(int[] all) { foreach (var i in all) { } } }";
        using var repo = new TempGitRepo();
        repo.Write("Loop.cs", loop);
        repo.Write("Loop.ts", loop);
        repo.Commit("init");
        Configure(repo, """{ "scopes": ["."], "filter": { "files": ["**/*.{cs,ts}"] } }""");

        Assert.Equal(new[] { ("Loop.cs", 2), ("Loop.ts", 1) }, Trends(repo).Files.Select(file => (file.FileName, file.Now.Complexity)));
    }

    [Fact]
    public void A_version_is_measured_only_once()
    {
        using var repo = new TempGitRepo();
        repo.Write("A.cs", Code(2));
        repo.Write("B.cs", Code(3));
        repo.Commit("init");
        repo.Write("A.cs", Code(4));
        repo.Commit("change");
        repo.Write("A.cs", Code(2));
        repo.Commit("back to the first version");
        var engine = Engine(repo);

        Assert.Equal(new[] { (1, 3), (2, 3), (3, 3) }, Progress());
        Assert.Empty(Progress());
        repo.Write("B.cs", Code(5));
        repo.Commit("change again");
        Assert.Equal(new[] { (1, 1) }, Progress());

        IEnumerable<(int Measured, int Total)> Progress()
        {
            var steps = new ConcurrentBag<(int, int)>();
            engine.TrendsOfAllFiles(progress: (measured, total) => steps.Add((measured, total)));
            return steps.Order();
        }
    }

    [Fact]
    public void Links_and_submodules_are_no_files()
    {
        using var repo = new TempGitRepo();
        repo.Write("A.cs", Code(2));
        repo.Commit("init");
        var target = repo.Git("rev-parse", "HEAD:A.cs").Trim();
        repo.Git("update-index", "--add", "--cacheinfo", $"120000,{target},Link.cs");
        repo.Git("update-index", "--add", "--cacheinfo", $"160000,{repo.Git("rev-parse", "HEAD").Trim()},Module.cs");
        repo.Git("commit", "-q", "-m", "link");
        Assert.Equal("A.cs", Assert.Single(Trends(repo).Files).FileName);

        repo.Git("update-index", "--cacheinfo", $"100644,{target},Link.cs");
        repo.Git("commit", "-q", "-m", "now it is a file");
        var link = Trends(repo).Files.Single(file => file.FileName == "Link.cs");
        Assert.Equal((0, "now it is a file"), (link.Rise, Assert.Single(link.Changes).Message));
        Assert.NotNull(link.Added);
    }

    [Fact]
    public void Files_whose_names_look_the_same_are_left_out()
    {
        using var repo = new TempGitRepo();
        repo.Write("A.cs", Code(2));
        repo.Commit("init");
        // Ä.cs and Ö.cs in Latin-1; not in the working tree, because not every file system allows such names.
        var names = new[] { """\304.cs""", """\326.cs""" };
        repo.Write("latin1.patch", string.Concat(names.Select(name =>
            $"diff --git \"a/{name}\" \"b/{name}\"\nnew file mode 100644\n--- /dev/null\n+++ \"b/{name}\"\n@@ -0,0 +1 @@\n+text\n")));
        repo.Git("apply", "--cached", "latin1.patch");
        repo.Git("commit", "-q", "-m", "from an old repository");

        Assert.Equal("A.cs", Assert.Single(Trends(repo).Files).FileName);
        Assert.Equal(2, Trends(repo).Commits);
    }

    [Fact]
    public void Only_the_last_months_count_when_that_is_the_limit()
    {
        var now = DateTimeOffset.Now;
        using var repo = new TempGitRepo();
        repo.Write("A.cs", Code(2));
        repo.Commit("two years ago", now.AddYears(-2));
        repo.Write("A.cs", Code(3));
        repo.Commit("last year", now.AddYears(-1));
        repo.Write("A.cs", Code(9));
        repo.Commit("rebased yesterday", now.AddDays(-1), authored: now.AddYears(-3));

        var result = Trends(repo, new Limits { LimitMonths = 1 });

        Assert.Equal((1, repo.Git("rev-parse", "HEAD~1").Trim()), (result.Commits, result.StartCommit));
        Assert.Equal((6, "rebased yesterday"), (result.Files.Single().Rise, result.Files.Single().Changes.Single().Message));
        Assert.Equal((now.AddYears(-1).Date, now.AddDays(-1).Date), (result.Start.LocalDateTime.Date, result.Files.Single().Changes.Single().Date.LocalDateTime.Date));
        Assert.Equal(2, Trends(repo, new Limits { LimitMonths = 18 }).Commits);
        Assert.Equal(1, Trends(repo, new Limits { LimitMonths = 18, LimitCommits = 1 }).Commits);
        Assert.Equal(3, Trends(repo, new Limits { LimitMonths = int.MaxValue }).Commits);
    }

    [Fact]
    public void Demo_mode_hides_the_authors()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/One.cs", Code(2));
        repo.Write("B/Two.cs", Code(2));
        repo.Commit("change");

        var files = new DetectiveEngine(new AnalysisOptions { Path = repo.Path, DemoMode = true }).Trends().Files;

        Assert.Equal(2, files.Count);
        Assert.All(files, file => Assert.Equal(new[] { "John Doe", "Max Muster" }, file.Changes.Select(change => change.Author)));
    }

    [Fact]
    public void A_canceled_analysis_stops()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        using var cancel = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() => Engine(repo).TrendsOfAllFiles(progress: (_, _) => cancel.Cancel(), cancel: cancel.Token));
    }

    [Fact]
    public void Says_what_is_wrong_with_the_repository()
    {
        using var empty = new TempGitRepo();
        Assert.StartsWith("git log failed: ", Assert.Throws<InvalidOperationException>(() => Trends(empty)).Message);

        using var damaged = TempGitRepo.WithTwoProjects();
        damaged.Write("B/Two.cs", Code(9_999));
        damaged.Commit("grow");
        damaged.Write("A/One.cs", Code(2));
        damaged.Commit("change");
        var blob = damaged.Git("rev-parse", "HEAD:B/Two.cs").Trim();
        var file = Path.Combine(damaged.Path, ".git", "objects", blob[..2], blob[2..]);
        var content = File.ReadAllBytes(file);
        File.SetAttributes(file, FileAttributes.Normal);
        File.WriteAllBytes(file, content[..^2_000]);
        // The latest commit does not need the file, but it is one of all files.
        var error = Assert.Throws<InvalidOperationException>(() => Engine(damaged).TrendsOfAllFiles(new Limits { LimitCommits = 1 })).Message;
        Assert.StartsWith("git cat-file failed: ", error);
        Assert.Contains(blob, error);

        File.Delete(file);
        Assert.StartsWith("git log failed: ", Assert.Throws<InvalidOperationException>(() => Trends(damaged)).Message);
        Assert.Equal($"git cat-file failed: {blob} missing",
            Assert.Throws<InvalidOperationException>(() => Engine(damaged).TrendsOfAllFiles(new Limits { LimitCommits = 1 })).Message);
    }

    private static DetectiveEngine Engine(TempGitRepo repo) => new(new AnalysisOptions { Path = repo.Path });

    private static TrendResult Trends(TempGitRepo repo, Limits? limits = null) => Engine(repo).Trends(limits: limits);

    private static IEnumerable<(string Author, string Message)> LatestChanges(TempGitRepo repo) =>
        Trends(repo).Files.OrderBy(file => file.FileName, StringComparer.Ordinal).Select(file => (file.Changes[^1].Author, file.Changes[^1].Message));

    private static void Configure(TempGitRepo repo, string json) => repo.Write(".detective/dotnet/config.json", json);

    /// <summary>One line for each decision, so that Git can compare the versions.</summary>
    private static string Code(int complexity) =>
        "class C\n{\n" + string.Concat(Enumerable.Range(1, complexity - 1).Select(i => $"    int M{i}(bool b) => b ? {i} : 0;\n")) + "    // end\n}";
}
