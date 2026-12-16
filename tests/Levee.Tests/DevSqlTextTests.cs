namespace Levee.Tests;

/// <summary>What a dev trace keeps of a command: its shape, every literal a placeholder, or nothing where that can't be told.</summary>
public sealed class DevSqlTextTests
{
    [Theory]
    [InlineData("select * from notes where id = $1", "select * from notes where id = $1")]
    [InlineData("select set_config('levee.scope', 'acme', true)", "select set_config(?, ?, ?)")]
    [InlineData("select 'it''s ada@acme.test'", "select ?")]
    [InlineData("select E'a\\'b', 1", "select ?, ?")]
    [InlineData("select E'a'\n'ada@acme.test'", "select ? ?")]
    [InlineData("select B'1010', X'ff', N'hi'", "select ?, ?, ?")]
    [InlineData("select U&'d\\0061t' UESCAPE '!' as x", "select ? as x")]
    [InlineData("select U&\"d!0061t\" UESCAPE '!' from t", "select U&\"d!0061t\" UESCAPE ? from t")]
    [InlineData("select $$ada@acme.test$$, $tag$x $$ y$tag$", "select ?, ?")]
    [InlineData("select $Tag$ x $tag$ ada@acme.test $Tag$", "select ?")]
    [InlineData("select 42, 3.14, .5, 1e-5, 0xFF, 1_000", "select ?, ?, ?, ?, ?, ?")]
    [InlineData("select true, false", "select ?, ?")]
    [InlineData("select t1.c2 from t1 where p0 = @p0 and x = :x", "select t1.c2 from t1 where p0 = @p0 and x = :x")]
    [InlineData("select \"Notes\".\"Text\" from \"Notes\"", "select \"Notes\".\"Text\" from \"Notes\"")]
    [InlineData("select 1::int", "select ?::int")]
    [InlineData("select 5 - 2", "select ? - ?")]
    [InlineData("select 1::numeric(10, 2), cast(2 as varchar(5))", "select ?::numeric(?, ?), cast(? as varchar(?))")]
    [InlineData("select x::int from t where y in (1, 2)", "select x::int from t where y in (?, ?)")]
    [InlineData("select * from jsonb_to_recordset($1::jsonb) as w(relation text, id text)", "select * from jsonb_to_recordset($1::jsonb) as w(relation text, id text)")]
    [InlineData("select * from f($1) as w(a numeric(10, 2), b text)", "select * from f($1) as w(a numeric(?, ?), b text)")]
    [InlineData("insert into \"Notes\" (\"Id\", \"Text\") values (@p0, @p1) returning xmin", "insert into \"Notes\" (\"Id\", \"Text\") values (@p0, @p1) returning xmin")]
    [InlineData("select coalesce(x, 0), count(*) over (partition by y) from t where z = any($1)", "select coalesce(x, ?), count(*) over (partition by y) from t where z = any($1)")]
    [InlineData("insert into balances values (1042, 8750)", "insert into balances values (?, ?)")]
    [InlineData("begin; select 1; commit", "begin; select ?; commit")]
    [InlineData("(select 1) union (select 2)", "(select ?) union (select ?)")]
    public void Every_literal_is_a_placeholder_and_the_shape_stays(string sql, string kept) => Assert.Equal(kept, DevSqlText.Strip(sql));

    [Theory]
    [InlineData("select 1 -- ada@acme.test\nfrom t", "select ? from t")]
    [InlineData("select /* ada /* nested */ still */ 1", "select ?")]
    // Postgres ends a line's comment at a carriage return: what follows it is read, a block comment's opener included.
    [InlineData("select 1 -- note\r/* opens\nprivate_sentinel */", "select ?")]
    public void A_comment_is_left_out_whatever_it_holds(string sql, string kept) => Assert.Equal(kept, DevSqlText.Strip(sql));

    [Theory]
    [InlineData("select 'unterminated")]
    [InlineData("select $tag$ never closed")]
    [InlineData("select /* never closed")]
    [InlineData("select \"never closed")]
    [InlineData("select E'trailing\\")]
    // With standard_conforming_strings off, this backslash escapes the quote, and the literal runs on past it.
    [InlineData("select 'a\\' , 'ada@acme.test'")]
    [InlineData("")]
    [InlineData(null)]
    public void Text_whose_literals_cant_be_told_apart_is_left_out(string? sql) => Assert.Null(DevSqlText.Strip(sql));

    // Each holds a value as a bare word: no lexer can tell it from a name, so the whole command's text goes.
    [Theory]
    [InlineData("set application_name to private_sentinel")]
    [InlineData("select 1; ALTER ROLE app SET application_name TO private_sentinel")]
    [InlineData("select 1; select null::app_type(private_sentinel)")]
    [InlineData("select cast(null as app_type(private_sentinel))")]
    [InlineData("select null::\"AppType\"(private_sentinel)")]
    [InlineData("select null::public.app_type(private_sentinel)")]
    [InlineData("select null::U&\"app_type\"(private_sentinel)")]
    [InlineData("select * from jsonb_to_recordset($1) as w(a app_type(private_sentinel))")]
    [InlineData("select * from jsonb_to_recordset($1) as w(a public.app_type(private_sentinel))")]
    [InlineData("select null::U&\"app_type\" /* between */ UESCAPE '!'(private_sentinel)")]
    [InlineData("select * from f($1) as w(ordinality public.app_type(private_sentinel))")]
    [InlineData("select app_type(private_sentinel) 'value'")]
    [InlineData("do $$ begin perform 1; end $$")]
    [InlineData("create role private_sentinel")]
    public void A_command_outside_what_can_be_read_safely_is_left_out_whole(string sql) => Assert.Null(DevSqlText.Strip(sql));

    [Fact]
    public void A_command_past_its_budget_isnt_read()
    {
        Assert.Null(DevSqlText.Strip("select " + new string('x', DevSqlText.Budget)));
    }

    [Fact]
    public void A_long_command_is_cut_after_its_literals_are_stripped()
    {
        var sql = "select " + string.Join(", ", Enumerable.Range(0, 2000).Select(i => $"c{i}")) + " from t where x = 'ada@acme.test'";

        var kept = DevSqlText.Strip(sql)!;

        Assert.Equal(DevSqlText.Cap + 1, kept.Length);
        Assert.EndsWith("…", kept, StringComparison.Ordinal);
        Assert.DoesNotContain("ada", kept, StringComparison.Ordinal);
    }

    [Fact]
    public void Whitespace_is_one_space()
    {
        Assert.Equal("select a from t where b = ?", DevSqlText.Strip("select a\n  from t\r\n\twhere b = 1\n"));
    }
}
