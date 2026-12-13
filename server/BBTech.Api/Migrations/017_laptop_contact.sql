-- When BBTech Laptop Tools last asked the Hub for work on a laptop. Tells staff whether a requested scan can run now.
-- Additive only; version 2.3.0 ignores the column. Reverse: ALTER TABLE laptops DROP COLUMN last_contact_at;
ALTER TABLE laptops ADD COLUMN last_contact_at timestamptz;
