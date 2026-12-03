# Support matrix

<!-- Generated from Build's catalogs by ReferencePagesTests; change the catalog and run the test with UPDATE_GOLDEN=1. -->

Build compiles a model written in DuckDB's SQL for each engine it is built on. This table says, for each construct of that SQL, whether each engine supports it (matrix version 22225ba279a8). A construct that is not in the table and is not one of the 87 verified node, function and type entries is reported as DDB-305.

| Construct | sqlserver | fabric | postgres |
| --- | --- | --- | --- |
| `op.div` | approximated | unverified | approximated |
| `fn.avg` | approximated | unverified | native |
| `fn.length` | approximated | unverified | native |
| `fn.try_cast` | approximated | unverified | unsupported |
| `type.cast_varchar_length` | approximated | unverified | approximated |
| `str.unicode_literal` | approximated | unverified | native |
| `str.eq` | approximated | unverified | native |
| `str.like.case` | approximated | unverified | native |
| `str.ilike` | translated | unverified | native |
| `str.concat` | approximated | unverified | approximated |
| `fn.current_date` | emulated | unverified | native |
| `fn.replace` | approximated | unverified | native |
| `fn.regexp` | translated (>= 17) | unverified | translated |
| `fn.generate_series` | translated (>= 16) | unverified | native |
| `syntax.qualify` | emulated | unverified | emulated |
| `syntax.group_by_ordinal` | unsupported | unverified | native |
| `syntax.group_by_all` | unsupported | unverified | unsupported |
| `type.list` | unsupported | unverified | unverified |
| `type.struct` | unsupported | unverified | unsupported |
| `fn.unnest` | unsupported | unverified | unverified |
| `fn.date_trunc` | approximated | unverified | native |
| `op.interval_add` | approximated | unverified | native |
| `fn.date_diff` | translated | unverified | approximated |
| `syntax.order_nulls` | emulated | unverified | native |
| `syntax.join.using` | unsupported | unverified | native |
| `syntax.join.natural` | unsupported | unverified | native |
| `syntax.distinct_on` | unverified | unverified | native |
| `syntax.sample` | unsupported | unverified | unsupported |
| `syntax.lateral` | translated | unverified | native |
| `syntax.values_list` | translated | unverified | native |
| `str.case_mapping` | approximated | unverified | approximated |
| `fn.pad` | unsupported | unverified | native |
| `fn.split_part` | unsupported | unverified | unsupported |
| `fn.contains` | unsupported | unverified | unsupported |
| `fn.mode` | unsupported | unverified | unsupported |
| `fn.corr` | unsupported | unverified | native |
| `fn.string_agg` | translated | unverified | unsupported |
| `fn.substring_negative` | unsupported | unverified | approximated |
| `syntax.recursive_cte` | approximated | unverified | native |
| `fn.greatest_least` | translated (>= 16) | unverified | native |
| `type.decimal_product_wide` | approximated | unverified | native |
| `fn.nth_value` | unsupported | unverified | native |
| `fn.json_extract_string` | approximated | unverified | unsupported |
| `fn.json_other` | unsupported | unverified | unsupported |
| `fn.json_array_length` | unsupported | unverified | unsupported |
| `fn.regexp_full_match` | translated (>= 17) | unverified | unsupported |
| `fn.regexp_extract` | translated (>= 17) | unverified | unsupported |
| `fn.regexp_replace` | translated (>= 17) | unverified | native |
| `fn.log` | approximated | unverified | native |
| `op.interval_text` | unsupported | unverified | native |
| `op.shift` | unsupported | unverified | translated |
| `fn.factorial` | unsupported | unverified | approximated |
| `fn.xor` | unsupported | unverified | native |
| `fn.power` | translated | unverified | translated |
| `fn.missing.statistics` | unsupported | unverified | unsupported |
| `fn.missing.statistics.sqlserver` | unsupported | unverified | native |
| `fn.missing.statistics.postgres` | native | native | unsupported |
| `fn.missing.picks` | unsupported | unverified | unsupported |
| `fn.missing.lists` | unsupported | unverified | unsupported |
| `fn.missing.lists.sqlserver` | unsupported | unverified | native |
| `fn.missing.encoding` | unsupported | unverified | unsupported |
| `fn.missing.encoding.sqlserver` | unsupported | unverified | native |
| `fn.missing.similarity` | unsupported | unverified | unsupported |
| `fn.missing.text` | unsupported | unverified | unsupported |
| `fn.missing.text.sqlserver` | unsupported | unverified | native |
| `fn.missing.json` | unsupported | unverified | unsupported |
| `fn.missing.json.sqlserver` | unsupported | unverified | native |
| `fn.missing.math` | unsupported | unverified | unsupported |
| `fn.missing.math.sqlserver` | unsupported | unverified | native |
| `fn.missing.math.postgres` | native | native | unsupported |
| `fn.missing.random` | unsupported | unverified | unsupported |
| `fn.missing.random.sqlserver` | unsupported | unverified | native |
| `fn.missing.internal` | unsupported | unverified | unsupported |
| `fn.normalized_interval` | unsupported | unverified | translated |
| `fn.missing.datetime` | unsupported | unverified | unsupported |
| `fn.missing.datetime.sqlserver` | unsupported | unverified | native |
| `fn.missing.datetime.postgres` | native | native | unsupported |
| `fn.date_unit` | unsupported | unverified | unsupported |
| `fn.strftime` | unsupported | unverified | unsupported |
| `fn.format` | unsupported | unverified | unsupported |
| `fn.age` | unsupported | unverified | native |

## Notes

- `op.div` on sqlserver: DuckDB 1.5 returns inf for x/0; the rewrite (CAST AS FLOAT / NULLIF) returns NULL.
- `op.div` on fabric: polyglot's fabric dialect emits plain `/` where its tsql dialect adds CAST AS FLOAT / NULLIF. On SQL Server that text is integer division (7/2 = 3, DuckDB gives 3.5); Fabric is expected to behave the same but this was not tested.
- `op.div` on postgres: Rewritten to DOUBLE PRECISION / NULLIF: x/0 gives NULL (not inf) and ROUND(<result>, n) fails (no round(double precision, int)).
- `fn.avg` on sqlserver: AVG over integers truncates (4, DuckDB gives 4.5714...); DECIMAL results have a different scale (spike/avg_decimal).
- `fn.avg` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.length` on sqlserver: LEN() ignores trailing spaces; DuckDB length() counts them (str.len). A query that went through lowering is rewritten by the target rule length-trailing-spaces (LEN(s + 'x') - 1) and no longer reports this; a query that is not lowered still does. LEN counts UTF-16 code units: a character outside the Basic Multilingual Plane (an emoji) counts as 2, DuckDB counts 1.
- `fn.length` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.try_cast` on sqlserver: TRY_CAST('' AS INT) is 0 on T-SQL, NULL in DuckDB. Lowered string-to-number and string-to-date casts are rewritten by the target rule try-cast-parse (blank becomes NULL) and no longer report this. Still differs: a string DuckDB reads as a number the engine refuses ('12.7' as INTEGER is 13, '1e3' as INTEGER is 1000; NULL on SQL Server).
- `fn.try_cast` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.try_cast` on postgres: No native try-cast: polyglot emits CAST, which raises an error on bad data. Lowered string-to-integer, -decimal and -double casts are rewritten by the target rule try-cast-parse (a CASE that tests the text and the range first) and no longer report this; a string-to-date cast, and any other TRY_CAST, still does. The same '12.7' and '1e3' differences as SQL Server apply.
- `type.cast_varchar_length` on sqlserver: CAST(x AS VARCHAR(n)) is emitted as VARCHAR(MAX): the length is lost. Declared `columns` stay the source of truth for lengths.
- `type.cast_varchar_length` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `type.cast_varchar_length` on postgres: Emitted as TEXT: the length is lost.
- `str.unicode_literal` on sqlserver: No N'...' prefix is emitted, so characters outside the database code page are corrupted. Matches only when the code page covers them.
- `str.unicode_literal` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `str.eq` on sqlserver: Equality, inequality and IN against string literals follow the target collation and trailing-space rules, not DuckDB's (str.eq.case, str.eq.trailing_space; DESIGN.md 7.4). Column-to-column comparisons are not yet detected (needs declared types).
- `str.eq` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `str.like.case` on sqlserver: LIKE follows the column collation: case-insensitive under *_CI_* collations, case-sensitive in DuckDB.
- `str.like.case` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `str.ilike` on sqlserver: Rewritten to LOWER(x) LIKE LOWER(y).
- `str.ilike` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `str.concat` on sqlserver: || becomes +, which adds numbers when both operands are numeric. Only safe for string operands. A lowered query is rewritten by the target rule concat-plus (every || is written as +, because the transpile leaves || inside the arguments of strpos, starts_with and the like) and casts non-text operands itself, so it no longer reports this.
- `str.concat` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `str.concat` on postgres: || on non-string operands is an error on Postgres; DuckDB concatenates them.
- `fn.current_date` on sqlserver: Written as CAST(GETDATE() AS DATE). The date is the one on each engine's own clock in its own time zone (DuckDB: its TimeZone setting, which `sample` and `test` use; SQL Server: the server's local time; PostgreSQL: the session TimeZone), so near midnight engines in different time zones return different dates. The spike matches on SQL Server 2022 and 2025 and PostgreSQL when the zones are the same (run with TZ=UTC), and does not when the DuckDB host is in another zone. Pass the date as a parameter when it must not depend on a clock.
- `fn.current_date` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.current_date` on postgres: CURRENT_DATE is the date in the session TimeZone; see the SQL Server note for what that means across time zones.
- `fn.replace` on sqlserver: REPLACE matches using the collation: case-insensitive under *_CI_* collations, case-sensitive in DuckDB.
- `fn.replace` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.regexp` on sqlserver: REGEXP_LIKE exists from SQL Server 2025 at database compatibility level 170 (version 17). It is not recognized on 2022, nor on a 2025 server at level 160 (checked on both): set targets.sqlserver.version to the level you run, 16 or 17.
- `fn.regexp` on fabric: Fabric support for REGEXP_LIKE not checked.
- `fn.regexp` on postgres: Rewritten to the ~ operator.
- `fn.generate_series` on sqlserver: Verified end to end by the conformance test Integer_series_become_the_engines_own_generate_series_and_join_to_tables. The spike run (2026-10-07) reports SYNTAX_ERR on SQL Server for polyglot's raw text (`GENERATE_SERIES(1, 5) AS g(x)`: the column list is not accepted); the renderer's own output, which is what the test runs, is. Integer series only (lowering refuses the rest). GENERATE_SERIES exists from SQL Server 2022 (version 16) and names its column `value`; the renderer drops the column list T-SQL does not accept.
- `fn.generate_series` on fabric: Fabric support for GENERATE_SERIES not checked.
- `syntax.qualify` on sqlserver: Rewritten to a subquery with a window column filtered in an outer WHERE.
- `syntax.qualify` on fabric: Microsoft documents QUALIFY as supported in Fabric Data Warehouse (T-SQL surface area, checked 2026-09-30) and polyglot leaves it in place. Not tested on Fabric; the SQL Server proxy rejects it.
- `syntax.qualify` on postgres: Rewritten to a subquery.
- `syntax.group_by_ordinal` on sqlserver: GROUP BY 1 is emitted unchanged; SQL Server rejects it at run time, and ScriptDOM accepts it. Name the columns.
- `syntax.group_by_ordinal` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `syntax.group_by_all` on sqlserver: GROUP BY ALL is emitted unchanged and is a syntax error on SQL Server 2022. List the grouping columns.
- `syntax.group_by_all` on fabric: Microsoft documents GROUP BY ALL as supported in Fabric Data Warehouse (T-SQL surface area, checked 2026-09-30) and polyglot emits it unchanged. Not tested on Fabric.
- `syntax.group_by_all` on postgres: Emitted unchanged; PostgreSQL 17 rejects it.
- `type.list` on sqlserver: List literals are emitted as [..], which T-SQL reads as a bracketed identifier.
- `type.list` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `type.list` on postgres: Rewritten to ARRAY[..]; semantics (indexing, NULL handling) not verified.
- `type.struct` on sqlserver: Struct/map literals are emitted unchanged and are a syntax error.
- `type.struct` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `type.struct` on postgres: Emitted unchanged; PostgreSQL rejects it.
- `fn.unnest` on sqlserver: UNNEST is not a T-SQL function.
- `fn.unnest` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.unnest` on postgres: Matched on one case; array semantics not verified.
- `fn.date_trunc` on sqlserver: Rewritten to DATETRUNC, which returns DATE for DATE input; DuckDB returns TIMESTAMP. The result type differs, so cast explicitly to the declared column type.
- `fn.date_trunc` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `op.interval_add` on sqlserver: DATE + INTERVAL becomes DATEADD and stays DATE; DuckDB returns TIMESTAMP. Cast explicitly to the declared column type.
- `op.interval_add` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.date_diff` on sqlserver: DATEDIFF counts boundaries, as DuckDB does, except for week, which counts boundaries from the first day of the week the session sets (@@DATEFIRST) where DuckDB counts whole periods of seven days: a lowered query is rewritten by the target rule date-diff-weeks (the days between, divided by seven, toward zero).
- `fn.date_diff` on fabric: Same text as SQL Server; Fabric not checked.
- `fn.date_diff` on postgres: day is exact. A lowered query is rewritten by the target rule date-diff-boundaries for year, quarter and month (the difference of the calendar fields, which counts the boundaries crossed as DuckDB does) and no longer reports this; polyglot alone writes AGE(), which counts whole elapsed months and years (2024-01-31 to 2024-03-01 is 2 months in DuckDB, 1 on PostgreSQL). week is rewritten by the target rule date-diff-weeks (below). The time units are as probed.
- `syntax.order_nulls` on sqlserver: Every ORDER BY is rewritten with a CASE WHEN x IS NULL expression to put NULLs last, as DuckDB does. This can defeat index use.
- `syntax.order_nulls` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `syntax.join.using` on sqlserver: JOIN ... USING is emitted unchanged and is a syntax error. Use ON.
- `syntax.join.using` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `syntax.join.natural` on sqlserver: NATURAL JOIN is emitted unchanged and is a syntax error. Use ON.
- `syntax.join.natural` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `syntax.distinct_on` on sqlserver: Rewritten to ROW_NUMBER() filtering. DuckDB picks an arbitrary row per key without ORDER BY, so a deterministic differential test is not possible. Add ORDER BY to the model.
- `syntax.distinct_on` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `syntax.sample` on sqlserver: USING SAMPLE is emitted unchanged and is a syntax error.
- `syntax.sample` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `syntax.sample` on postgres: Emitted unchanged; PostgreSQL rejects it.
- `syntax.lateral` on sqlserver: Rewritten to CROSS APPLY.
- `syntax.lateral` on fabric: Same text as SQL Server; Fabric support for APPLY not checked.
- `syntax.values_list` on sqlserver: A VALUES list (inline or as `(VALUES ...) AS t(a, b)`) is the table value constructor on both engines. Lowering gives every cell DuckDB's column type (a cast of the cell), names the columns col0, col1, ... as DuckDB does, and refuses a column type the engines cannot hold exactly (TINYINT, unsigned and 128-bit integers, TIME, intervals, lists, structs). A list that reads the columns of another table (`LATERAL (VALUES (t.a, ...))`, or a correlated list inside EXISTS or a scalar subquery) is lowered as a lateral join, which is CROSS APPLY (OUTER APPLY for LEFT JOIN LATERAL ... ON TRUE) on SQL Server and LATERAL on PostgreSQL; a list with a subquery in a cell is refused. SQL Server takes 1000 rows in one constructor: the target rule values-chunks writes a longer list as UNION ALL of lists of 1000. Verified on SQL Server 2022 by the conformance tests in ValuesListConformance.
- `syntax.values_list` on fabric: Fabric is expected to follow SQL Server (1000 rows per constructor, the same rule); nothing was run there.
- `str.case_mapping` on sqlserver: UPPER and LOWER use the engine's Unicode tables: DuckDB maps 'ß' to 'ẞ', SQL Server leaves it. ASCII and the usual accents agree.
- `str.case_mapping` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `str.case_mapping` on postgres: Under the C collation (the usual profile for PostgreSQL) upper() and lower() change ASCII letters only: 'é' stays 'é'. Under a UTF-8 locale collation they agree with DuckDB.
- `fn.pad` on sqlserver: SQL Server has no LPAD or RPAD before 2025. A lowered query is rewritten by the target rule pad-to-length (LEFT(REPLICATE(p, n), n - LEN(s)) + s, and LEFT(s, n) for a string that is too long, as DuckDB cuts it) when the length is a literal up to 4000 and the pad a non-empty literal, and no longer reports this; any other use still does.
- `fn.pad` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.split_part` on sqlserver: SQL Server has no split_part, and STRING_SPLIT returns a table (one character as the separator, and the position only from 2022). Split with CHARINDEX and SUBSTRING, or load the pieces some other way.
- `fn.split_part` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.split_part` on postgres: DuckDB's split_part reaches the plan as array_extract(string_split(s, sep), n), which PostgreSQL does not have. A lowered query is rewritten by the target rule split-part (PostgreSQL's own split_part, which also gives '' past the last piece) and no longer reports this; string_split anywhere else still does. Differs: position 0 is an error on PostgreSQL and '' in DuckDB.
- `fn.contains` on sqlserver: CONTAINS is a full-text predicate on SQL Server, not a function. Write strpos(s, x) > 0 (CHARINDEX) or LIKE.
- `fn.contains` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.contains` on postgres: There is no contains(text, text) function. Write strpos(s, x) > 0.
- `fn.mode` on sqlserver: No MODE aggregate. Group and count, then take the top row.
- `fn.mode` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.mode` on postgres: mode() is an ordered-set aggregate there (mode() WITHIN GROUP (ORDER BY x)), which polyglot does not produce.
- `fn.corr` on sqlserver: No CORR aggregate.
- `fn.corr` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.string_agg` on sqlserver: STRING_AGG(x, sep) WITHIN GROUP (ORDER BY ...). The separator and the ORDER BY are kept by lowering. NULL values are skipped, as in DuckDB.
- `fn.string_agg` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.string_agg` on postgres: polyglot writes LISTAGG for PostgreSQL, which has no such function (string_agg is the PostgreSQL name). A lowered query is rewritten by the target rule string-agg-array (array_to_string(array_agg(x ORDER BY ...), sep): NULLs skipped, NULL for no rows) and no longer reports this; a string_agg without a separator still does.
- `fn.substring_negative` on sqlserver: A negative start counts from the end of the string in DuckDB; SUBSTRING does not do that (and the two-argument form needs a length, which lowering adds). Use right(s, n) or substr(s, length(s) - n + 1).
- `fn.substring_negative` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.substring_negative` on postgres: A negative start does not count from the end: SUBSTRING(s FROM -2) is the whole string.
- `syntax.recursive_cte` on sqlserver: The lowerer writes WITH RECURSIVE and the transpile drops the keyword. SQL Server stops at 100 levels of recursion (error 530) where DuckDB goes on, allows only UNION ALL between the parts (error 252 otherwise) and, in the anchor and the recursive part, wants every column to have the same type: the lowerer casts text and decimal columns in both parts. OPTION (MAXRECURSION n) cannot be put in a view, so a deeper hierarchy fails loudly there.
- `syntax.recursive_cte` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.greatest_least` on sqlserver: GREATEST and LEAST exist from SQL Server 2022 (version 16). Both skip NULL arguments, as DuckDB does (the engine probes compare them with NULLs in the data).
- `fn.greatest_least` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `type.decimal_product_wide` on sqlserver: A product of decimals that would be wider than 38 digits: DuckDB casts the operands to DECIMAL(38, s) and multiplies exactly (and raises an error on overflow); SQL Server cuts the scale of the result to 6 (never below) and rounds there, at every product of a chain. A chain of products with more than 6 decimals in all can differ in the last digit after the final cast (observed: a price times a discount times an exchange rate, in the fourth decimal). Keep the scales of a chain at 6 or less in all, round between the steps, or multiply as DOUBLE and round.
- `type.decimal_product_wide` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.nth_value` on sqlserver: SQL Server has no NTH_VALUE (FIRST_VALUE and LAST_VALUE only). Rank the rows with row_number() and take the one at the position, in a CTE or a subquery.
- `fn.nth_value` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.json_extract_string` on sqlserver: Rewritten to JSON_VALUE, which gives the same text for a scalar, NULL for a missing path, and agrees on the probes (numbers, booleans, nested names, array positions, null). It gives NULL where DuckDB gives the JSON text of an object or an array. The result is nvarchar(4000).
- `fn.json_extract_string` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.json_extract_string` on postgres: polyglot writes `x ->> '$.a.b'`, which PostgreSQL rejects for text and which takes a key, not a path. A lowered query with a literal path of names and positions is rewritten by the target rule json-extract-string (json_extract_path_text) and no longer reports this; a computed path or a wildcard still does. The text of an object keeps the spacing of the document (DuckDB writes it without) ({"x": 1}).
- `fn.json_other` on sqlserver: json_extract returns JSON (a string keeps its quotes), which JSON_QUERY does not (it returns objects and arrays only); json_valid, json_type and json_keys have no counterpart. Use json_extract_string for a scalar, or keep the document apart from the query.
- `fn.json_other` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.json_other` on postgres: json_extract is written as json_extract_path, which takes json (not text) and returns json; json_valid is not a function (PostgreSQL 16 has `IS JSON`). Use json_extract_string for a scalar.
- `fn.json_array_length` on sqlserver: SQL Server has no JSON_ARRAY_LENGTH. Count the elements with OPENJSON in a subquery.
- `fn.json_array_length` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.json_array_length` on postgres: A lowered query is rewritten by the target rule json-array-length (the text is cast to json) and no longer reports this. A value that is not an array raises on PostgreSQL where DuckDB gives 0.
- `fn.regexp_full_match` on sqlserver: SQL Server 2025 (version 17, database compatibility level 170) only: REGEXP_LIKE does not exist on 2022 nor on a 2025 server at level 160. A lowered query is rewritten by the target rule regexp-full-match (the pattern anchored, as DuckDB's full match is) and agrees with DuckDB on the probed patterns; the flavors (both RE2-like) are not compared beyond them.
- `fn.regexp_full_match` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.regexp_full_match` on postgres: polyglot writes the unanchored `~` operator, so a partial match counts. A lowered query is rewritten by the target rule regexp-full-match (the pattern anchored) and no longer reports this. DuckDB's RE2 and PostgreSQL's ARE agree on common patterns, not on all.
- `fn.regexp_extract` on sqlserver: SQL Server 2025 (version 17) only. A lowered query with a literal group number is rewritten by the target rule regexp-extract to REGEXP_SUBSTR with the group, and '' for no match or a group that did not take part (REGEXP_SUBSTR gives NULL; DuckDB gives '').
- `fn.regexp_extract` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.regexp_extract` on postgres: PostgreSQL has no regexp_extract. A lowered query with a literal group number is rewritten by the target rule regexp-extract (regexp_match, '' for no match) and no longer reports this.
- `fn.regexp_replace` on sqlserver: SQL Server 2025 (version 17) only. REGEXP_REPLACE replaces every match unless it is given the occurrence; DuckDB replaces the first, or all with the 'g' flag. A lowered query is rewritten by the target rule regexp-replace-first (occurrence 1, or 0 for 'g'). Other option strings ('i', 's') are not translated. (A 2025 server at level 160 has REGEXP_REPLACE too; a project at version 16 does not use it.)
- `fn.regexp_replace` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.log` on sqlserver: log(x) is the base-10 logarithm in DuckDB and the natural logarithm in T-SQL (log(2.5): 0.398 and 0.916). A query is rewritten by the target rule log-base-ten (LOG10(x)) and no longer reports this. log(b, x) is written LOG(x, b) and agrees.
- `fn.log` on fabric: The target rule log-base-ten is applied; not run on Fabric.
- `op.interval_text` on sqlserver: SQL Server has no interval type. The target rule interval-dateadd writes `date + INTERVAL '1 month 2 days 03:04:05'` (and `-`, an interval on the left, and sums of constant intervals) as nested DATEADD calls in DuckDB's order: months, then days, then the time. What reaches this row is an interval the rule cannot read exactly: text with a unit written short (`1 d`), a fraction of a day, month or year, a count that is not a literal, or an interval multiplied or divided. Write the parts as separate intervals (INTERVAL 1 MONTH + INTERVAL 2 DAY), or compute the date by hand.
- `op.interval_text` on fabric: The target rule interval-dateadd is applied; not run on Fabric.
- `op.shift` on sqlserver: T-SQL has no << or >> (SQL Server 2022 has LEFT_SHIFT and RIGHT_SHIFT, which wrap silently and fill with zeros). A lowered query is rewritten by the target rules shift-left and shift-right (exact arithmetic: a product in DECIMAL(38, 0) cast back to the type, and a floor division by a power of two) and no longer reports this; a model that is not lowered still does. Only SMALLINT, INTEGER and BIGINT are shifted.
- `op.shift` on fabric: The same target rules are applied; not run on Fabric.
- `op.shift` on postgres: PostgreSQL's << wraps silently on overflow (DuckDB raises) and its >> takes the count modulo the width. A lowered query is rewritten by shift-left (a product, cast back, which raises on overflow) and shift-right (>> for the counts inside the width, 0 outside, as in DuckDB). With the rewrites turned off the engine's own operators apply.
- `fn.factorial` on sqlserver: SQL Server has no factorial. A lowered query is rewritten by the target rule factorial-table (the 34 exact values, DECIMAL(38, 0); an overflow error for any other number, as in DuckDB) and no longer reports this.
- `fn.factorial` on fabric: The same target rule is applied; not run on Fabric.
- `fn.factorial` on postgres: PostgreSQL's factorial gives a numeric for 34 and beyond where DuckDB raises. A lowered query is rewritten by factorial-table and no longer reports this.
- `fn.xor` on sqlserver: T-SQL's exclusive or is the operator ^. A lowered query is rewritten by the target rule bit-operators (a ^ b) and no longer reports this.
- `fn.xor` on fabric: The same target rule is applied; not run on Fabric.
- `fn.power` on sqlserver: power(x, y), pow and the operators ^ and ** are POWER on doubles (a whole-number constant is written as a double: T-SQL's POWER(2, -1) is 0). Where DuckDB gives Infinity or NaN (an overflow, 0 to a negative power, a negative base to a fraction) SQL Server raises an error.
- `fn.power` on fabric: Observed on SQL Server only; no Fabric engine was available to test.
- `fn.power` on postgres: As on SQL Server: where DuckDB gives Infinity or NaN PostgreSQL raises an error.
- `fn.missing.statistics` on sqlserver: SQL Server 2022 has no function named APPROX_TOP_K, ENTROPY, FAVG, FSUM, KAHAN_SUM, SUMKAHAN, KURTOSIS, KURTOSIS_POP, SKEWNESS, MAD, SEM, PRODUCT, HISTOGRAM, STATS, IS_HISTOGRAM_OTHER_BIN (the engine answers 'is not a recognized built-in function name'). Compute it from SUM, COUNT and the other aggregates in a subquery (or in a DuckDB step before the load).
- `fn.missing.statistics` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.statistics` on postgres: PostgreSQL 17 has no function named APPROX_TOP_K, ENTROPY, FAVG, FSUM, KAHAN_SUM, SUMKAHAN, KURTOSIS, KURTOSIS_POP, SKEWNESS, MAD, SEM, PRODUCT, HISTOGRAM, STATS, IS_HISTOGRAM_OTHER_BIN (not in pg_proc). Compute it from SUM, COUNT and the other aggregates in a subquery (or in a DuckDB step before the load).
- `fn.missing.statistics.sqlserver` on sqlserver: SQL Server 2022 has no function named COVAR_POP, COVAR_SAMP, REGR_AVGX, REGR_AVGY, REGR_COUNT, REGR_INTERCEPT, REGR_R2, REGR_SLOPE, REGR_SXX, REGR_SXY, REGR_SYY, BIT_AND, BIT_OR, BIT_XOR (the engine answers 'is not a recognized built-in function name'). Compute it from SUM, COUNT and the other aggregates in a subquery (or in a DuckDB step before the load).
- `fn.missing.statistics.sqlserver` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.statistics.postgres` on postgres: PostgreSQL 17 has no function named APPROX_COUNT_DISTINCT, EQUI_WIDTH_BINS (not in pg_proc). Compute it from SUM, COUNT and the other aggregates in a subquery (or in a DuckDB step before the load).
- `fn.missing.picks` on sqlserver: SQL Server 2022 has no function named ARG_MAX, ARG_MAX_NULL, ARG_MAX_NULLS_LAST, ARG_MIN, ARG_MIN_NULL, ARG_MIN_NULLS_LAST, ARGMAX, ARGMIN, MAX_BY, MIN_BY, FIRST, LAST (the engine answers 'is not a recognized built-in function name'). Rank the rows with row_number() (ORDER BY the value) in a CTE or subquery and take the one at position 1.
- `fn.missing.picks` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.picks` on postgres: PostgreSQL 17 has no function named ARG_MAX, ARG_MAX_NULL, ARG_MAX_NULLS_LAST, ARG_MIN, ARG_MIN_NULL, ARG_MIN_NULLS_LAST, ARGMAX, ARGMIN, MAX_BY, MIN_BY, FIRST, LAST (not in pg_proc). Rank the rows with row_number() (ORDER BY the value) in a CTE or subquery and take the one at position 1.
- `fn.missing.lists` on sqlserver: SQL Server 2022 has no function named ARRAY_SLICE, ARRAY_VALUE, LIST_ELEMENT, LIST_EXTRACT, LIST_PACK, LIST_SLICE, UNPIVOT_LIST, STRING_SPLIT_REGEX, STR_SPLIT_REGEX, REGEXP_EXTRACT_ALL (the engine answers 'is not a recognized built-in function name'). A list, array or row is a type the engines do not have as a value (the matrix row type.list); split text with a join to a numbers table, or keep the pieces in separate columns.
- `fn.missing.lists` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.lists` on postgres: PostgreSQL 17 has no function named ARRAY_SLICE, ARRAY_VALUE, LIST_ELEMENT, LIST_EXTRACT, LIST_PACK, LIST_SLICE, UNPIVOT_LIST, STRING_SPLIT_REGEX, STR_SPLIT_REGEX, REGEXP_EXTRACT_ALL (not in pg_proc). A list, array or row is a type the engines do not have as a value (the matrix row type.list); split text with a join to a numbers table, or keep the pieces in separate columns.
- `fn.missing.lists.sqlserver` on sqlserver: SQL Server 2022 has no function named LIST, ARRAY_AGG, ROW, SPLIT, STR_SPLIT, STRING_TO_ARRAY, REGEXP_SPLIT_TO_ARRAY (the engine answers 'is not a recognized built-in function name'). A list, array or row is a type the engines do not have as a value (the matrix row type.list); split text with a join to a numbers table, or keep the pieces in separate columns.
- `fn.missing.lists.sqlserver` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.encoding` on sqlserver: SQL Server 2022 has no function named BASE64, TO_BASE64, FROM_BASE64, BIN, TO_BINARY, UNBIN, FROM_BINARY, UNHEX, FROM_HEX, BITSTRING, URL_ENCODE, URL_DECODE, TO_BASE, MD5_NUMBER, SHA1, HASH (the engine answers 'is not a recognized built-in function name'). Binary and text encodings are written differently on each engine (and over UTF-16 on SQL Server); do the conversion in the source or in DuckDB, or write it with the engine's own function in a native query.
- `fn.missing.encoding` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.encoding` on postgres: PostgreSQL 17 has no function named BASE64, TO_BASE64, FROM_BASE64, BIN, TO_BINARY, UNBIN, FROM_BINARY, UNHEX, FROM_HEX, BITSTRING, URL_ENCODE, URL_DECODE, TO_BASE, MD5_NUMBER, SHA1, HASH (not in pg_proc). Binary and text encodings are written differently on each engine (and over UTF-16 on SQL Server); do the conversion in the source or in DuckDB, or write it with the engine's own function in a native query.
- `fn.missing.encoding.sqlserver` on sqlserver: SQL Server 2022 has no function named HEX, TO_HEX, ENCODE, DECODE (the engine answers 'is not a recognized built-in function name'). Binary and text encodings are written differently on each engine (and over UTF-16 on SQL Server); do the conversion in the source or in DuckDB, or write it with the engine's own function in a native query.
- `fn.missing.encoding.sqlserver` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.similarity` on sqlserver: SQL Server 2022 has no function named DAMERAU_LEVENSHTEIN, EDITDIST3, HAMMING, MISMATCHES, JACCARD, JARO_SIMILARITY, JARO_WINKLER_SIMILARITY, LEVENSHTEIN (the engine answers 'is not a recognized built-in function name'). String distances are not built in to the engines; compute them in DuckDB (a DuckDB step) or in the source.
- `fn.missing.similarity` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.similarity` on postgres: PostgreSQL 17 has no function named DAMERAU_LEVENSHTEIN, EDITDIST3, HAMMING, MISMATCHES, JACCARD, JARO_SIMILARITY, JARO_WINKLER_SIMILARITY, LEVENSHTEIN (not in pg_proc). String distances are not built in to the engines; compute them in DuckDB (a DuckDB step) or in the source.
- `fn.missing.text` on sqlserver: SQL Server 2022 has no function named ORD, STRLEN, STRIP_ACCENTS, NFC_NORMALIZE, PRINTF, REGEXP_ESCAPE, LEFT_GRAPHEME, RIGHT_GRAPHEME, LENGTH_GRAPHEME, SUBSTRING_GRAPHEME, NOT_LIKE_ESCAPE, ILIKE_ESCAPE, NOT_ILIKE_ESCAPE, PARSE_DIRNAME, PARSE_DIRPATH, PARSE_FILENAME, PARSE_PATH, FORMAT_BYTES, FORMATREADABLESIZE, FORMATREADABLEDECIMALSIZE, PARSE_FORMATTED_BYTES (the engine answers 'is not a recognized built-in function name'). No counterpart on the engines; use the string functions the matrix lists, or prepare the text in the source.
- `fn.missing.text` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.text` on postgres: PostgreSQL 17 has no function named ORD, STRLEN, STRIP_ACCENTS, NFC_NORMALIZE, PRINTF, REGEXP_ESCAPE, LEFT_GRAPHEME, RIGHT_GRAPHEME, LENGTH_GRAPHEME, SUBSTRING_GRAPHEME, NOT_LIKE_ESCAPE, ILIKE_ESCAPE, NOT_ILIKE_ESCAPE, PARSE_DIRNAME, PARSE_DIRPATH, PARSE_FILENAME, PARSE_PATH, FORMAT_BYTES, FORMATREADABLESIZE, FORMATREADABLEDECIMALSIZE, PARSE_FORMATTED_BYTES (not in pg_proc). No counterpart on the engines; use the string functions the matrix lists, or prepare the text in the source.
- `fn.missing.text.sqlserver` on sqlserver: SQL Server 2022 has no function named LIKE_ESCAPE, PG_SIZE_PRETTY (the engine answers 'is not a recognized built-in function name'). No counterpart on the engines; use the string functions the matrix lists, or prepare the text in the source.
- `fn.missing.text.sqlserver` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.json` on sqlserver: SQL Server 2022 has no function named JSON_CONTAINS, JSON_MERGE_PATCH, JSON_PRETTY, JSON_SERIALIZE_PLAN, JSON_SERIALIZE_SQL, JSON_STRUCTURE, JSON_TRANSFORM, JSON_TRANSFORM_STRICT, FROM_JSON, FROM_JSON_STRICT (the engine answers 'is not a recognized built-in function name'). The JSON functions other than json_extract_string and json_array_length (matrix rows fn.json_*) have no counterpart; extract the value with json_extract_string, or keep the document apart from the query.
- `fn.missing.json` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.json` on postgres: PostgreSQL 17 has no function named JSON_CONTAINS, JSON_MERGE_PATCH, JSON_PRETTY, JSON_SERIALIZE_PLAN, JSON_SERIALIZE_SQL, JSON_STRUCTURE, JSON_TRANSFORM, JSON_TRANSFORM_STRICT, FROM_JSON, FROM_JSON_STRICT (not in pg_proc). The JSON functions other than json_extract_string and json_array_length (matrix rows fn.json_*) have no counterpart; extract the value with json_extract_string, or keep the document apart from the query.
- `fn.missing.json.sqlserver` on sqlserver: SQL Server 2022 has no function named JSON_EXISTS (the engine answers 'is not a recognized built-in function name'). The JSON functions other than json_extract_string and json_array_length (matrix rows fn.json_*) have no counterpart; extract the value with json_extract_string, or keep the document apart from the query.
- `fn.missing.json.sqlserver` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.math` on sqlserver: SQL Server 2022 has no function named EVEN, GAMMA, LGAMMA, NEXTAFTER, SIGNBIT, BAR (the engine answers 'is not a recognized built-in function name'). No counterpart on the engines; write it with arithmetic the engines have, or compute it in the source.
- `fn.missing.math` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.math` on postgres: PostgreSQL 17 has no function named EVEN, GAMMA, LGAMMA, NEXTAFTER, SIGNBIT, BAR (not in pg_proc). No counterpart on the engines; write it with arithmetic the engines have, or compute it in the source.
- `fn.missing.math.sqlserver` on sqlserver: SQL Server 2022 has no function named GCD, LCM, GREATEST_COMMON_DIVISOR, LEAST_COMMON_MULTIPLE, ISFINITE (the engine answers 'is not a recognized built-in function name'). No counterpart on the engines; write it with arithmetic the engines have, or compute it in the source.
- `fn.missing.math.sqlserver` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.math.postgres` on postgres: PostgreSQL 17 has no function named ROUND_EVEN, ROUNDBANKERS (not in pg_proc). No counterpart on the engines; write it with arithmetic the engines have, or compute it in the source.
- `fn.missing.random` on sqlserver: SQL Server 2022 has no function named UUIDV7 (the engine answers 'is not a recognized built-in function name'). A random or time-ordered identifier is not reproducible across engines (and a rendered script must be deterministic): generate it in the source or in the engine's own native query.
- `fn.missing.random` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.random` on postgres: PostgreSQL 17 has no function named UUIDV7 (not in pg_proc). A random or time-ordered identifier is not reproducible across engines (and a rendered script must be deterministic): generate it in the source or in the engine's own native query.
- `fn.missing.random.sqlserver` on sqlserver: SQL Server 2022 has no function named UUIDV4, GEN_RANDOM_UUID, UUID_EXTRACT_VERSION, SETSEED (the engine answers 'is not a recognized built-in function name'). A random or time-ordered identifier is not reproducible across engines (and a rendered script must be deterministic): generate it in the source or in the engine's own native query.
- `fn.missing.random.sqlserver` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.internal` on sqlserver: SQL Server 2022 has no function named ALIAS, VECTOR_TYPE, IN_SEARCH_PATH (the engine answers 'is not a recognized built-in function name'). A DuckDB internal with no counterpart on the engines.
- `fn.missing.internal` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.internal` on postgres: PostgreSQL 17 has no function named ALIAS, VECTOR_TYPE, IN_SEARCH_PATH (not in pg_proc). A DuckDB internal with no counterpart on the engines.
- `fn.normalized_interval` on sqlserver: normalized_interval(x) is DuckDB's own wrapper for comparing, ordering and testing intervals for equality (a month counts as 30 days). Neither engine has it, and SQL Server has no interval type. Compare the parts instead: date_diff('day', a, b) or date_part on the dates.
- `fn.normalized_interval` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.normalized_interval` on postgres: normalized_interval(x) is DuckDB's own wrapper for comparing intervals; PostgreSQL has no such function. The target rule normalized-interval writes x: PostgreSQL's interval comparison is the same ordering (a month counts as 30 days; 1600 of 1600 pairs of ages ordered identically).
- `fn.missing.datetime` on sqlserver: SQL Server 2022 has no function named EPOCH_NS, EPOCH_US, NANOSECOND, TIMEZONE_HOUR, TIMEZONE_MINUTE, TIME_BUCKET, STRPTIME, TRY_STRPTIME, MAKE_TIMESTAMP_MS, MAKE_TIMESTAMP_NS, DATE_SUB, DATESUB (the engine answers 'is not a recognized built-in function name'). These date and time functions have no counterpart on the engines; the parts of a date are read with date_part (year, month, day, quarter, week, isoyear, yearweek, dow, isodow, doy, decade, century, millennium, era, julian, epoch, hour, minute, second, millisecond, microsecond), cut with date_trunc and counted with date_diff.
- `fn.missing.datetime` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.datetime` on postgres: PostgreSQL 17 has no function named EPOCH_NS, EPOCH_US, NANOSECOND, TIMEZONE_HOUR, TIMEZONE_MINUTE, TIME_BUCKET, STRPTIME, TRY_STRPTIME, MAKE_TIMESTAMP_MS, MAKE_TIMESTAMP_NS, DATE_SUB, DATESUB (not in pg_proc). These date and time functions have no counterpart on the engines; the parts of a date are read with date_part (year, month, day, quarter, week, isoyear, yearweek, dow, isodow, doy, decade, century, millennium, era, julian, epoch, hour, minute, second, millisecond, microsecond), cut with date_trunc and counted with date_diff.
- `fn.missing.datetime.sqlserver` on sqlserver: SQL Server 2022 has no function named EPOCH_MS, TIMEZONE, MAKE_TIMESTAMP, MAKE_TIMESTAMPTZ, TO_TIMESTAMP (the engine answers 'is not a recognized built-in function name'). These date and time functions have no counterpart on the engines; the parts of a date are read with date_part (year, month, day, quarter, week, isoyear, yearweek, dow, isodow, doy, decade, century, millennium, era, julian, epoch, hour, minute, second, millisecond, microsecond), cut with date_trunc and counted with date_diff.
- `fn.missing.datetime.sqlserver` on fabric: The text is the same as for SQL Server, where the function does not exist; not run on Fabric.
- `fn.missing.datetime.postgres` on postgres: PostgreSQL 17 has no function named AGO (not in pg_proc). These date and time functions have no counterpart on the engines; the parts of a date are read with date_part (year, month, day, quarter, week, isoyear, yearweek, dow, isodow, doy, decade, century, millennium, era, julian, epoch, hour, minute, second, millisecond, microsecond), cut with date_trunc and counted with date_diff.
- `fn.date_unit` on sqlserver: Only the units the tool translates exactly are accepted by date_part (year month day quarter doy dow isodow week isoyear yearweek decade century millennium era julian epoch hour minute second millisecond microsecond), date_trunc and date_diff (year quarter month week day hour minute second millisecond microsecond decade century millennium); they are rewritten by the target rules date-part-units, date-trunc-units and date-diff-units (table FunctionTemplates, each unit run against DuckDB and both engines). Any other unit, or a unit that is not a literal, is refused: the engines name them differently or count them differently.
- `fn.date_unit` on fabric: The same target rules are applied; not run on Fabric.
- `fn.date_unit` on postgres: Only the units the tool translates exactly are accepted (see SQL Server); any other, or a unit that is not a literal, is refused.
- `fn.strftime` on sqlserver: FORMAT and TO_CHAR do not use DuckDB's letters (%A %B %j come out as A B DDD). A lowered query writes strftime out as the pieces of its text for the specifiers %Y %y %m %d %H %M %S %f %j %I %p %a %A %b %B %w %u %% and the unpadded %-d %-m %-H %-I %-M %-S %-j, and refuses any other specifier (week numbers, zones, locale formats) with its name; only a model that is not lowered reaches this row.
- `fn.strftime` on fabric: The same lowering; not run on Fabric.
- `fn.strftime` on postgres: As on SQL Server: TO_CHAR writes %A as %A. A lowered query is rewritten into pieces of text; a model that is not lowered reaches this row.
- `fn.format` on sqlserver: DuckDB's format('{}|{}', a, b) takes {} placeholders; T-SQL's FORMAT takes a value and a .NET pattern. A lowered query writes the placeholders {} out as a concatenation of text (arguments of type VARCHAR, integers and DATE) and refuses {:05d} and the other specifications and arguments whose text differs between DuckDB and the engines (DOUBLE); only a model that is not lowered reaches this row.
- `fn.format` on fabric: The same lowering; not run on Fabric.
- `fn.format` on postgres: PostgreSQL's format is printf-like (%s): format('{}|{}', a, b) comes back unchanged. A lowered query writes {} out as a concatenation; a model that is not lowered reaches this row.
- `fn.age` on sqlserver: SQL Server has no AGE and no interval type. The target rule age-parts writes date_part(unit, age(a, b)) for year, month, day, hour, minute and second, and the comparison, ordering and equality of an age with an interval or another age, in T-SQL with DuckDB's borrowing rule (proven equal on 5449 pairs). What reaches this row cannot be exact: an age as a value or output column, in arithmetic, with the epoch or a sub-second part, over TIMESTAMP WITH TIME ZONE, or over an operand that holds a subquery or a random value (the expression repeats it). Write date_diff('month', a, b) or compute the parts.
- `fn.age` on fabric: The same target rule is applied; not run on Fabric.
- `fn.age` on postgres: PostgreSQL's AGE is DuckDB's exactly (5449 of 5449 pairs). The second of an age is the whole second (rule age-second); an age as an output column has no DDL type.

## Rewrites

A rewrite changes the SQL written for an engine so that the engine gives DuckDB's answer. An optional rewrite is turned off with `rewrites: { fidelity: native }` or `rewrites: { disable: [name] }` in `dbdatabuild.yml` or in a model. A required one cannot be turned off on the engines it names.

| Rewrite | Layer | Required on | What it does | Without it |
| --- | --- | --- | --- | --- |
| `float-width` | target | sqlserver, fabric, postgres | FLOAT, FLOAT4, REAL and FLOAT(n) up to 24 are written REAL (32 bits), FLOAT8 and FLOAT(n) from 25 are DOUBLE (64 bits), in a cast, a column definition and a VALUES cell, as in DuckDB | the transpile writes FLOAT as T-SQL's FLOAT, which is 8 bytes, and FLOAT(n), FLOAT4 and FLOAT8 as written (REAL(24) and FLOAT8 are not SQL Server types) |
| `length-trailing-spaces` | target | optional | length() counts trailing spaces: LEN(s + 'x') - 1 | LEN() ignores trailing spaces |
| `round-double` | both | postgres | round(double, n) scales, rounds half away from zero and unscales | SQL Server rounds the decimal text of the double (2.675 is 2.67); PostgreSQL has no round(double precision, integer) and the query is refused there |
| `try-cast-parse` | both | optional | TRY_CAST of text to a number or date gives NULL for blank text and for text that is not a number | SQL Server gives 0 or 1900-01-01 for blank text; PostgreSQL has no TRY_CAST and raises on bad data |
| `double-to-int` | both | optional | CAST(double AS integer) rounds half to even | SQL Server cuts the fraction (2.9 is 2) |
| `decimal-to-int` | lowering | optional | CAST(decimal AS integer) rounds half away from zero | SQL Server cuts the fraction (2.5 is 2) |
| `double-to-decimal` | lowering | optional | CAST(double AS DECIMAL(p, s)) scales by 10^s and rounds half away from zero (0.285 is 0.28) | SQL Server converts the exact binary value (819.025 is 819.02), PostgreSQL the shortest text (0.285 is 0.29) |
| `avg-double` | lowering | optional | avg of integers or decimals is a DOUBLE | the engine's own result type (SQL Server: integer average truncated, decimal average a decimal) |
| `sum-widen` | lowering | optional | sum of integers is widened so it cannot overflow (DuckDB sums into HUGEINT) | SQL Server's SUM of an INT raises an overflow error past 2^31 |
| `date-to-timestamp` | lowering | optional | date_trunc and date arithmetic with an interval give a TIMESTAMP, as in DuckDB | the engine keeps a DATE |
| `weekday-datefirst` | target | sqlserver, fabric | date_part('dow' \| 'isodow') counted from a fixed Sunday or Monday | DATEPART(weekday) depends on the session's @@DATEFIRST, and a rendered script that reads session state is refused (DDB-319) |
| `date-diff-boundaries` | target | optional | date_diff('year' \| 'month' \| 'quarter') counts boundaries crossed | PostgreSQL's AGE() counts whole elapsed periods (2024-01-31 to 2024-03-01 is 1 month) |
| `date-diff-weeks` | target | optional | date_diff('week') is the days between over seven, toward zero | SQL Server counts week boundaries from @@DATEFIRST; PostgreSQL's cast rounds |
| `date-plus-days` | both | sqlserver, fabric | date + n and date - n add and take away days | SQL Server refuses `date + int` (operand type clash) |
| `concat-plus` | target | sqlserver, fabric | every \|\| is written as + before the transpile | polyglot leaves \|\| inside strpos(), position() and starts_with(), a syntax error on SQL Server |
| `pad-to-length` | target | sqlserver, fabric | lpad and rpad with a literal length and pad are written out | SQL Server has no LPAD or RPAD (before 2025) |
| `split-part` | target | postgres, spark | split_part is PostgreSQL's own | the plan's array_extract(string_split(...)) does not exist on PostgreSQL |
| `json-extract-string` | target | postgres | json_extract_string(x, '$.a.b[1]') with a simple literal path is the chain json_extract_path(json_extract_path(x::json, 'a'), 'b') ... json_extract_path_text(..., 1) | polyglot writes `x ->> '$.a.b'`, which PostgreSQL rejects for text and which takes a key, not a path |
| `json-array-length` | target | postgres | json_array_length(x) casts the text to json | PostgreSQL's json_array_length takes json, not text |
| `regexp-full-match` | target | postgres, spark | regexp_full_match(s, p) matches the whole text: the pattern is anchored | polyglot writes the unanchored `~`, so a partial match counts |
| `regexp-extract` | target | postgres, sqlserver | regexp_extract(s, p, n) is the nth group of regexp_match (REGEXP_SUBSTR with the group on SQL Server 2025), or '' when nothing matches | PostgreSQL has no regexp_extract |
| `division-by-zero` | target | optional | a / b is Infinity, -Infinity or NaN when b is 0, as DuckDB gives | Spark 4 (ANSI mode) raises DIVIDE_BY_ZERO |
| `concat-skips-null` | target | spark | concat(a, b) treats NULL as empty text: written as concat_ws('', a, b) | Spark's concat gives NULL when any argument is NULL |
| `regexp-replace-flags` | target | spark | regexp_replace with the 'g' flag drops it (Spark replaces every match) and writes group references as $1 | Spark reads the fourth argument as a start position, and \1 as a literal |
| `substring-bounds` | target | optional | substr with a literal start below 1 or a negative length, and left with a negative count, give what DuckDB gives | Spark counts a start of 0 as 1 and gives '' for a negative length or count |
| `week-of-year` | target | spark | week(d) is EXTRACT(WEEK FROM d), the ISO week | Spark has no function named week |
| `mod-function` | target | oracle, bigquery | a % b is written MOD(a, b) | the transpile leaves `%`, which Oracle and BigQuery do not have |
| `varchar-length` | target | oracle | CAST(x AS VARCHAR) is VARCHAR2(4000) | a VARCHAR without a length is a CLOB on Oracle, which most functions refuse |
| `left-right-substr` | target | oracle | left(s, n) and right(s, n) with a positive literal n are SUBSTR | Oracle has no LEFT or RIGHT |
| `date-diff-argument-order` | target | bigquery | date_diff('day' \| 'month' \| 'quarter' \| 'year', a, b) is DATE_DIFF(b, a, PART) | the transpile writes DuckDB's argument order with the part as a column name |
| `regexp-replace-first` | target | optional | regexp_replace replaces the first match, or every match with the 'g' flag: the occurrence is written out (1, or 0) | SQL Server's REGEXP_REPLACE replaces every match |
| `now-with-zone` | target | optional | now() and current_timestamp are SYSDATETIMEOFFSET(), a point in time | GETDATE() is the server's local clock without a zone: stored in a column with a zone it is read as UTC, wrong by the server's offset |
| `log-base-ten` | target | optional | log(x) with one argument is the base-10 logarithm: LOG10(x) | T-SQL's LOG(x) is the natural logarithm (log(2.5) is 0.916 where DuckDB gives 0.398) |
| `log-with-base` | target | postgres | log(b, x) is ln(x) / ln(b) in double arithmetic, which is how DuckDB computes it | PostgreSQL's log(b, x) takes numeric: with a double precision argument the call fails (function log(integer, double precision) does not exist) |
| `interval-dateadd` | target | sqlserver, fabric | date + INTERVAL of several units (or an interval written as text, in front of the date, or a sum of intervals) is one DATEADD per part: the months, then the days, then the time, as DuckDB adds them | the transpile reads '1 month 2 days 03:04:05' as one unit and drops the rest (2024-01-15 + that is 2024-02-15 where DuckDB gives 2024-02-17 03:04:05); SQL Server has no interval type |
| `values-chunks` | target | sqlserver, fabric | a VALUES list of more than 1000 rows is UNION ALL of lists of at most 1000 rows | SQL Server refuses more than 1000 row value expressions in one VALUES constructor (error 10738) |
| `bit-operators` | target | sqlserver, fabric | xor(a, b) is a ^ b, and a whole-number literal beyond the INT range next to & or \| is a BIGINT | the transpile writes XOR(a, b), which T-SQL does not have (PostgreSQL's # is written without a rule); T-SQL reads 4294967295 as a numeric, which & and \| refuse next to a bigint |
| `shift-left` | both | sqlserver, fabric | a << n is a times 2^n in exact arithmetic, cast back to the type: a result that does not fit raises, as in DuckDB | T-SQL has no << (SQL Server 2022's LEFT_SHIFT wraps silently: 1 << 31 is -2147483648); PostgreSQL's << wraps silently too |
| `shift-right` | both | sqlserver, fabric | a >> n keeps the sign (the floor of a / 2^n), and is 0 for a count of 0 below or the width and above, as in DuckDB | T-SQL has no >> (RIGHT_SHIFT fills with zeros: RIGHT_SHIFT(-8, 1) is 2147483644); PostgreSQL's >> agrees for counts inside the width and takes the count modulo it outside |
| `factorial-table` | target | sqlserver, fabric, postgres | factorial(n) and n! are the exact value for 0 to 33 and an overflow error otherwise, as in DuckDB (a HUGEINT, written as DECIMAL(38, 0)) | SQL Server has no factorial; PostgreSQL's factorial gives a numeric for 34 and beyond where DuckDB raises |
| `hyperbolic-functions` | target | sqlserver, fabric | cosh, sinh, tanh, acosh, asinh and atanh are written with EXP, LN and SQRT (a series near 0 and a limit for large arguments keep the digits); they agree with DuckDB to about 12 significant digits | SQL Server has none of them ('COSH' is not a recognized built-in function name); PostgreSQL has them all |
| `cube-root` | target | sqlserver, fabric | cbrt(x) is the signed cube root: POWER(\|x\|, 1/3) with one Newton step, so a perfect cube comes out whole | SQL Server has no CBRT; PostgreSQL has it |
| `atan2-atn2` | target | sqlserver, fabric | atan2(y, x) is ATN2(y, x) | SQL Server calls it ATN2 (ATAN2 is not a recognized built-in function name) |
| `log2-ratio` | target | sqlserver, fabric, postgres | log2(x) is ln(x) / ln(2) | neither engine has log2 |
| `day-month-names` | target | sqlserver, fabric, postgres | dayname(d) and monthname(d) are the English names from the weekday and month numbers (the weekday counted from a fixed Sunday, as in weekday-datefirst) | SQL Server has DATENAME and PostgreSQL to_char, which follow the session's language |
| `ends-with` | target | sqlserver, fabric, postgres | ends_with(s, p) and suffix(s, p) are right(s, length(p)) = p | neither engine has ends_with |
| `prefix-alias` | target | sqlserver, fabric, postgres | prefix(s, p) is starts_with(s, p) | neither engine has prefix |
| `float-classification` | target | postgres | isnan(x) and isinf(x) compare with NaN and the infinities | PostgreSQL has no isnan or isinf |
| `last-day` | target | postgres | last_day(d) is the month's first day plus one month minus one day, as a DATE | PostgreSQL has no last_day (SQL Server's EOMONTH is written by the transpile) |
| `gcd-lcm-names` | target | postgres | greatest_common_divisor and least_common_multiple are PostgreSQL's gcd and lcm | PostgreSQL knows them only by the short names |
| `trunc-digits` | both | postgres | trunc(double, n) is trunc(x * 10^n) / 10^n in double arithmetic, as DuckDB does it (a FLOAT is cut as its exact value and is a FLOAT again) | PostgreSQL has trunc(numeric, integer) only: trunc(double precision, integer) does not exist |
| `date-part-units` | target | sqlserver, fabric, postgres | date_part(unit, x) with DuckDB's meaning for week and isoyear (ISO), yearweek, decade, century, millennium, era, julian, epoch (seconds with a fraction), millisecond and microsecond (counted from the start of the minute), second (whole), and a DATE read as a timestamp for the time units | SQL Server's week is the US week and it has no isoyear, decade, century, era or epoch; DATEPART refuses an hour of a DATE; PostgreSQL has no yearweek, era-less julian forms or epoch(x) through the transpile and gives a fractional second |
| `date-trunc-units` | target | sqlserver, fabric, postgres | date_trunc for week (Monday), decade, century and millennium (the year rounded down: 2024 is 2000-01-01), and the time units of a DATE | SQL Server's DATETRUNC starts the week on Sunday and has no decade, century or millennium; PostgreSQL's century and millennium start in year 1 |
| `date-diff-units` | target | sqlserver, fabric, postgres | date_diff for decade, century and millennium (the difference of the year divided and rounded down), and the time units through DATEDIFF_BIG | SQL Server's DATEDIFF overflows an int for milliseconds over 24 days and has no decade, century or millennium; PostgreSQL's AGE() gives an interval where DuckDB gives a number |
| `age-parts` | target | sqlserver, fabric | date_part(unit, age(a, b)) for year, month, day, hour, minute and second, and normalized_interval(age(...)) (the number of microseconds with the sign, a month counting 30 days) are written out in T-SQL with DuckDB's borrowing rule; age as a value, in arithmetic or with other parts is refused (DDB-301) | SQL Server has no AGE ('AGE' is not a recognized built-in function name) and no interval type |
| `normalized-interval` | target | postgres | normalized_interval(x) is x: PostgreSQL's own interval comparison is the same ordering (a month is 30 days) | PostgreSQL has no normalized_interval (function normalized_interval(interval) does not exist) |
| `age-second` | target | optional | date_part('second', age(a, b)) is the whole second: trunc of the extract | PostgreSQL's extract of the second of an age is fractional (-45.5) where DuckDB gives the whole second (-45) |
| `covariance-exact` | target | optional | covar_pop, covar_samp and regr_sxy are sum(xy) - sum(x) * sum(y) / n in NUMERIC, exact to the digits of the inputs | PostgreSQL accumulates in double precision with an unstable update: next to a 1e10 outlier two independent columns have a covariance of -334 where DuckDB gives 0 |
| `string-agg-array` | target | postgres | string_agg is array_to_string(array_agg(... ORDER BY ...), sep) | polyglot writes LISTAGG, which PostgreSQL does not have |
