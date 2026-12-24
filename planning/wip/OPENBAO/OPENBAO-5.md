# OPENBAO-5 work in progress

Built: the nodes' policy narrowed to the raft autopilot state (read), the raft snapshot (read) and revoke-self, without OpenBao's default
policy; a reconciler policy and role (ACL policies and certificate roles only) for a certificate of the kind `reconciler` of the zone; a Docker
test on a three-node cluster. Not yet: docs, the proposal on which certificate gets the reconciler role, the host-image CI failure.
