-- The state databases of the compose files' servers, on their PostgreSQL (the service `state`): the image's own init makes `console`
-- (POSTGRES_DB), this makes the members'. Each server keeps its state in a database of its own. `warehouse` is the database services.yml builds a
-- Build project on (build-refresh.sh).
CREATE DATABASE gateway;
CREATE DATABASE runner;
CREATE DATABASE workspace;
CREATE DATABASE warehouse;
