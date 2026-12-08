-- deferred
-- Phone calls placed by bots and calls that ring the user are no longer product features. The
-- previous release still reads and writes these tables until it stops.
DROP TABLE IF EXISTS phone_calls;
DROP TABLE IF EXISTS phone_lines;
DROP TABLE IF EXISTS call_push_devices;
