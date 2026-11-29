-- Helpers every sample query shares. A sample query is a SELECT that returns the rows of one source; `seed` and `scale` are
-- variables: `dbdatabuild project sample-data --seed 7 --scale 600` sets them, and the same two numbers always give the same rows.
SET VARIABLE scale = coalesce(getvariable('scale'), 300);       -- how many customers; orders, lines, shipments and returns follow from them

-- A number in [0, 1) that depends only on the row, a salt (to make different columns independent) and the seed.
CREATE OR REPLACE MACRO rnd(i, salt) AS (hash(i, salt, getvariable('seed')) % 1000000) / 1000000.0;

-- A whole number in [0, n) with the same property.
CREATE OR REPLACE MACRO pick(i, salt, n) AS CAST(floor(rnd(i, salt) * n) AS INTEGER);
