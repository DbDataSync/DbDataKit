-- The state databases of the compose files' servers, on their PostgreSQL (the service `state`): the image's own init makes `console`
-- (POSTGRES_DB), this makes the Gateway's. Each server keeps its state in a database of its own.
CREATE DATABASE gateway;
