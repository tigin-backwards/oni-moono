# Pipe network rebuilds

U60 only (the game's code it changes is new in U60). After each rebuild of the gas or the liquid
pipe networks, the game tells every pipe in the colony, gas and liquid alike: each pipe segment
looks up its own network and adds or removes "Pipe Network Requires Building Intake" (a network
with no building taking from it), and each pipe with Pipe Flow arrows checks whether its overlay
is open. That is one or two handlers for every pipe on each rebuild, and a rebuild comes with
every pipe or pipe building built, removed, broken or repaired.

With `fast-pipe-rebuilds`, the pipes register with one handler instead, which runs the game's own
check (`Conduit.RefreshInvalidNetworkStatusItem`) for the pipes of the rebuilt kind, for the
other kind's pipes while their networks wait for a rebuild of their own, and for pipes not checked
since they were built; and the arrows' update for the arrows of the rebuilt kind while its Pipe
Flow overlay is open, as their own handler does. A pipe of the other kind it skips would come out
of the check unchanged: its networks change only in their own rebuild, after which every pipe of
that kind is checked, or through a removal that marks them for one. A mod's handler on the same
event still gets it. A pipe whose handler is a mod's override keeps its own subscription, and
once a mod patches either handler, the check, the flow's rebuild trigger or the network
managers' update or removal, every pipe's handler runs on every rebuild until the game restarts.

With `ONI_VERIFY_PIPE_NETWORK_STATUS=1` (or `ONI_TWEAK_VERIFY=1`), after every rebuild each
pipe's status items are checked against the game's check run as a shadow (would it add or remove
an item now?), each arrow handler skipped against its own condition, and every 64th rebuild the
registered pipes against the colony's; Player.log reports
`fast-pipe-rebuilds: N rebuilds, N of N pipe refreshes made, N of N flow-arrow handlers run, 0 mismatches`
every 200 rebuilds or 30 s, and a line for each mismatch.
