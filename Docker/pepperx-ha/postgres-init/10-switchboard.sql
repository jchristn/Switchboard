-- Switchboard's own role and database inside the PepperX PostgreSQL container.
-- Runs once, on a fresh volume (docker-entrypoint-initdb.d). On an existing volume, run it by hand:
--   docker exec -i <postgres container> psql -U pepperx -d pepperx < postgres-init/10-switchboard.sql
CREATE ROLE switchboard WITH LOGIN PASSWORD 'switchboard';
CREATE DATABASE switchboard OWNER switchboard;
