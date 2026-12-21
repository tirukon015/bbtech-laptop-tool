-- Undo of 033: removes the stored lifecycle counts. They are a copy of what ITMS answered; nothing else is touched.
DROP TABLE IF EXISTS itms_lifecycle;
DELETE FROM schema_migrations WHERE name = '033_itms_lifecycle.sql';
