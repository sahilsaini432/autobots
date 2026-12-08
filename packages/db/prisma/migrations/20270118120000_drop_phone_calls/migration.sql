-- deferred
-- Phone calls placed by bots are no longer a product feature. The previous release still
-- reads and writes these tables until it stops.
DROP TABLE IF EXISTS phone_calls;
DROP TABLE IF EXISTS phone_lines;
